using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Core.Logging;
using Core.Resources;
using UnityEngine;
using UnityEngine.Serialization;

namespace Core.Audio
{
    /// <summary>管理音乐、二维音效和可选的三维发声器池与监听器。</summary>
    [DefaultExecutionOrder(-10500)]
    public sealed class AudioManager : MonoBehaviour
    {
        /// <summary>三维音效发声器池的默认容量。</summary>
        private const int DefaultSpatialSourceCount = 16;

        /// <summary>当前运行会话中成功初始化的唯一音频组件。</summary>
        private static AudioManager activeInstance;

        /// <summary>播放背景音乐的二维 AudioSource，必须位于当前 AudioResident 节点。</summary>
        [Tooltip("播放背景音乐的二维 AudioSource；必须与 AudioManager 位于同一节点，且不能与音效源相同。")]
        [SerializeField] private AudioSource musicSource;

        /// <summary>通过 PlayOneShot 叠加播放二维音效的 AudioSource，必须位于当前 AudioResident 节点。</summary>
        [Tooltip("叠加播放音效的二维 AudioSource；必须与 AudioManager 位于同一节点，且不能与音乐源相同。")]
        [FormerlySerializedAs("soundSource")]
        [SerializeField] private AudioSource sound2DSource;

        /// <summary>在不同世界坐标独立播放三维音效的固定 AudioSource 池；每个元素必须位于不同的子节点。</summary>
        [Tooltip("三维音效固定发声器池；必须绑定 当前节点子层级中与池容量匹配的不同节点上的 AudioSource，池满时新请求不播放。")]
        [SerializeField] private AudioSource[] sound3DSources = new AudioSource[0];

        /// <summary>三维音效发声器池容量，设为 0 时关闭三维播放。</summary>
        [Tooltip("三维音效发声器数量；设为 0 时仅播放二维音频。")]
        [SerializeField, Min(0)] private int sound3DPoolSize = DefaultSpatialSourceCount;

        /// <summary>控制运行时是否自动补齐所需的音频组件。</summary>
        [Tooltip("启用时在运行时复用或创建缺失的音频组件；关闭时校验手动接线。")]
        [SerializeField] private bool autoCreateMissingComponents = true;

        /// <summary>控制是否由本组件管理跟随主相机的监听器。</summary>
        [Tooltip("启用时由 AudioManager 管理跟随 MainCamera 的监听器；关闭时由项目自行管理。")]
        [SerializeField] private bool manageAudioListener = true;

        /// <summary>三维音效保持满音量的最小距离，单位为 Unity 世界单位。</summary>
        [Tooltip("三维音效对数衰减的最小距离，单位为 Unity 世界单位；必须为有限正数且不大于最大距离，默认 5。")]
        [SerializeField, Min(0.01f)] private float sound3DMinDistance = 5f;

        /// <summary>三维音效衰减到最远范围的最大距离，单位为 Unity 世界单位。</summary>
        [Tooltip("三维音效对数衰减的最大距离，单位为 Unity 世界单位；必须为有限正数且不小于最小距离，默认 50。")]
        [SerializeField, Min(0.01f)] private float sound3DMaxDistance = 50f;

        /// <summary>整个运行会话唯一的常驻 AudioListener，必须位于 AudioResident 子层级。</summary>
        [Tooltip("全项目唯一的常驻 AudioListener；必须位于 AudioResident 子层级，并由同节点 AutoAudioListenerFollower 跟随 MainCamera。")]
        [SerializeField] private AudioListener audioListener;

        /// <summary>当前组件是否已经建立可接受播放请求的运行时状态。</summary>
        private bool initialized;

        /// <summary>按资源地址共享加载任务和组件持有的音频句柄；失败结果保留到停用，避免重复加载和告警。</summary>
        private readonly Dictionary<string, Task<ResourceHandle<AudioClip>>> audioClips =
            new Dictionary<string, Task<ResourceHandle<AudioClip>>>(StringComparer.Ordinal);

        /// <summary>按地址记录启用帧合并的二维音效上次实际播放帧；组件停用时清空。</summary>
        private readonly Dictionary<string, int> sound2DPlaybackFrames =
            new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>按地址记录启用帧合并的三维音效上次实际播放帧；与二维音效独立计算。</summary>
        private readonly Dictionary<string, int> sound3DPlaybackFrames =
            new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>取消本次启动期间的资源等待与延迟播放；组件停用时取消并释放。</summary>
        private CancellationTokenSource playbackCancellation;

        /// <summary>标识最新音乐请求，防止先发请求在加载较晚完成时覆盖新音乐；停止音乐也会使旧请求失效。</summary>
        private int musicRequestVersion;

        /// <summary>记录音乐是否由本组件暂停，用于区分暂停与自然播放结束。</summary>
        private bool musicPaused;

        /// <summary>获取当前已初始化的唯一音频组件。</summary>
        /// <exception cref="InvalidOperationException">没有已初始化且启用的 AudioManager 时抛出。</exception>
        public static AudioManager Instance => activeInstance != null && activeInstance.IsStarted
            ? activeInstance
            : throw new InvalidOperationException(
                "AudioManager is not initialized. Ensure an active AudioManager exists in the scene.");

        /// <summary>尝试获取当前已初始化且可用的唯一音频组件，供允许脱离固定启动场景运行的功能和测试安全跳过音频。</summary>
        /// <param name="instance">成功时返回当前唯一音频组件；失败时返回 <see langword="null"/>。</param>
        /// <returns>存在已初始化且启用的音频组件时返回 <see langword="true"/>，否则返回 <see langword="false"/>。</returns>
        public static bool TryGetInstance(out AudioManager instance)
        {
            instance = activeInstance != null && activeInstance.IsStarted ? activeInstance : null;
            return instance != null;
        }

        /// <summary>获取组件是否已经建立有效引用、取消源和唯一实例所有权。</summary>
        public bool IsStarted => initialized && activeInstance == this && isActiveAndEnabled;

        /// <summary>获取音乐音量，范围为 0 到 1；不写入本地存储。</summary>
        public float MusicVolume { get; private set; } = 1f;

        /// <summary>获取音效音量，范围为 0 到 1；不写入本地存储。</summary>
        public float SoundVolume { get; private set; } = 1f;

        /// <summary>获取当前可用的三维发声器池容量。</summary>
        public int SpatialSourceCapacity => sound3DSources == null ? 0 : sound3DSources.Length;

        /// <summary>在组件加载时争取唯一实例并初始化所需的音频组件。</summary>
        private void Awake()
        {
            EnsureInitialized();
        }

        /// <summary>启用时幂等恢复域重载或显式停用后释放的运行状态。</summary>
        private void OnEnable()
        {
            EnsureInitialized();
        }

        /// <summary>停用时取消异步请求并归还全部音频资源占用，避免迟到结果访问已停用 AudioSource。</summary>
        private void OnDisable()
        {
            Shutdown();
        }

        /// <summary>销毁时再次执行幂等清理，确保资源句柄和静态实例均已释放。</summary>
        private void OnDestroy()
        {
            Shutdown();
        }

        /// <summary>建立唯一实例、验证序列化组件并创建本轮播放取消源。</summary>
        /// <exception cref="InvalidOperationException">AudioSource 或 AudioListener 场景接线无效时抛出。</exception>
        private void EnsureInitialized()
        {
            if (initialized || !isActiveAndEnabled)
            {
                return;
            }

            if (activeInstance != null && activeInstance != this)
            {
                DisableDuplicatePlaybackComponents();
                enabled = false;
                CoreLog.Warning(LogCategory.Audio,
                    "[AudioManager] Duplicate AudioManager was disabled. Keep only one active AudioManager.",
                    this);
                return;
            }

            if (autoCreateMissingComponents && sound3DPoolSize >= 0)
            {
                EnsureSceneComponents();
            }

            ValidateSceneReferences();
            if (sound3DPoolSize == 0)
            {
                sound3DSources = Array.Empty<AudioSource>();
            }

            activeInstance = this;
            musicSource.playOnAwake = false;
            musicSource.spatialBlend = 0f;
            musicSource.volume = MusicVolume;
            sound2DSource.playOnAwake = false;
            sound2DSource.spatialBlend = 0f;
            sound2DSource.volume = SoundVolume;
            ConfigureSpatialSources();
            playbackCancellation = new CancellationTokenSource();
            initialized = true;
        }

        /// <summary>复用或创建当前配置所需的音频组件。</summary>
        private void EnsureSceneComponents()
        {
            AudioSource[] rootSources = GetComponents<AudioSource>();
            if (musicSource == null || musicSource.gameObject != gameObject)
            {
                musicSource = EnsureRootSource(musicSource, sound2DSource, rootSources);
            }

            sound2DSource = EnsureRootSource(sound2DSource, musicSource, rootSources);

            if (manageAudioListener)
            {
                EnsureListener();
            }

            if (sound3DPoolSize > 0)
            {
                EnsureSpatialSources();
            }
        }

        private AudioSource EnsureRootSource(AudioSource source, AudioSource reserved, AudioSource[] rootSources)
        {
            if (source != null && source.gameObject == gameObject && source != reserved)
            {
                return source;
            }

            foreach (AudioSource candidate in rootSources)
            {
                if (candidate != reserved)
                {
                    return candidate;
                }
            }

            return gameObject.AddComponent<AudioSource>();
        }

        private void EnsureListener()
        {
            if (audioListener == null)
            {
                foreach (AudioListener candidate in GetComponentsInChildren<AudioListener>(true))
                {
                    if (candidate.transform != transform)
                    {
                        audioListener = candidate;
                        break;
                    }
                }

                if (audioListener == null)
                {
                    GameObject listenerNode = new GameObject("AudioListener");
                    listenerNode.transform.SetParent(transform, false);
                    audioListener = listenerNode.AddComponent<AudioListener>();
                }
            }

            if (audioListener.transform.IsChildOf(transform) &&
                audioListener.GetComponent<AutoAudioListenerFollower>() == null)
            {
                audioListener.gameObject.AddComponent<AutoAudioListenerFollower>();
            }
        }

        private void EnsureSpatialSources()
        {
            var sources = new List<AudioSource>(sound3DPoolSize);
            var usedNodes = new HashSet<Transform>();
            if (sound3DSources != null)
            {
                foreach (AudioSource source in sound3DSources)
                {
                    if (sources.Count == sound3DPoolSize)
                    {
                        break;
                    }

                    if (IsChildSource(source) && usedNodes.Add(source.transform))
                    {
                        sources.Add(source);
                    }
                }
            }

            if (sources.Count < sound3DPoolSize)
            {
                Transform pool = transform.Find("Sound3DPool");
                if (pool == null)
                {
                    pool = new GameObject("Sound3DPool").transform;
                    pool.SetParent(transform, false);
                }

                foreach (AudioSource source in pool.GetComponentsInChildren<AudioSource>(true))
                {
                    if (sources.Count == sound3DPoolSize)
                    {
                        break;
                    }

                    if (usedNodes.Add(source.transform))
                    {
                        sources.Add(source);
                    }
                }

                for (int index = 0; sources.Count < sound3DPoolSize; index++)
                {
                    string nodeName = $"Sound3D_{index:00}";
                    Transform node = pool.Find(nodeName);
                    if (node == null)
                    {
                        node = new GameObject(nodeName).transform;
                        node.SetParent(pool, false);
                    }

                    if (usedNodes.Add(node))
                    {
                        sources.Add(node.gameObject.AddComponent<AudioSource>());
                    }
                }
            }

            sound3DSources = sources.ToArray();
        }

        private bool IsChildSource(AudioSource source) =>
            source != null && source.transform != transform && source.transform.IsChildOf(transform);

        /// <summary>校验当前配置要求的音频组件引用和三维发声参数。</summary>
        /// <exception cref="InvalidOperationException">任一引用缺失、重复、归属错误或三维距离配置无效时抛出。</exception>
        private void ValidateSceneReferences()
        {
            if (sound3DPoolSize < 0)
            {
                throw new InvalidOperationException("AudioManager spatial pool size must be non-negative.");
            }

            if (musicSource == null || sound2DSource == null)
            {
                throw new InvalidOperationException(
                    "AudioManager requires music and 2D sound AudioSource references.");
            }

            if (musicSource == sound2DSource)
            {
                throw new InvalidOperationException(
                    "AudioManager musicSource and sound2DSource must reference different AudioSource components.");
            }

            if (musicSource.gameObject != gameObject || sound2DSource.gameObject != gameObject)
            {
                throw new InvalidOperationException(
                    "AudioManager music and 2D sound AudioSources must be on the same GameObject as the manager.");
            }

            if (manageAudioListener)
            {
                if (audioListener == null || !audioListener.transform.IsChildOf(transform))
                {
                    throw new InvalidOperationException(
                        "AudioManager requires an AudioListener in its hierarchy.");
                }

                if (audioListener.GetComponent<AutoAudioListenerFollower>() == null)
                {
                    throw new InvalidOperationException(
                        "AudioManager AudioListener requires AutoAudioListenerFollower on the same GameObject.");
                }
            }

            if (sound3DPoolSize == 0)
            {
                return;
            }

            if (sound3DSources == null || sound3DSources.Length != sound3DPoolSize)
            {
                throw new InvalidOperationException(
                    $"AudioManager requires exactly {sound3DPoolSize} spatial AudioSource components.");
            }

            if (!IsFinitePositive(sound3DMinDistance) ||
                !IsFinitePositive(sound3DMaxDistance) ||
                sound3DMaxDistance < sound3DMinDistance)
            {
                throw new InvalidOperationException(
                    "AudioManager 3D distance range must be finite, positive and ordered Min <= Max.");
            }

            for (int index = 0; index < SpatialSourceCapacity; index++)
            {
                AudioSource source = sound3DSources[index];
                if (!IsChildSource(source))
                {
                    throw new InvalidOperationException(
                        $"AudioManager spatial AudioSource at index {index} is missing or outside its child pool.");
                }

                for (int previousIndex = 0; previousIndex < index; previousIndex++)
                {
                    AudioSource previous = sound3DSources[previousIndex];
                    if (previous == source || previous.transform == source.transform)
                    {
                        throw new InvalidOperationException(
                            "AudioManager spatial AudioSource entries must use distinct components and transforms.");
                    }
                }
            }
        }

        /// <summary>把 AudioManager 的统一空间参数应用到全部固定三维发声器，并清除场景误配的播放状态。</summary>
        private void ConfigureSpatialSources()
        {
            for (int index = 0; index < SpatialSourceCapacity; index++)
            {
                AudioSource source = sound3DSources[index];
                source.Stop();
                source.clip = null;
                source.playOnAwake = false;
                source.loop = false;
                source.spatialBlend = 1f;
                source.rolloffMode = AudioRolloffMode.Logarithmic;
                source.minDistance = sound3DMinDistance;
                source.maxDistance = sound3DMaxDistance;
                source.dopplerLevel = 0f;
                source.spread = 0f;
                source.volume = SoundVolume;
            }
        }

        /// <summary>让重复组件立即失去播放和监听能力，等待重复 Resident 按既有流程销毁所属层级。</summary>
        private void DisableDuplicatePlaybackComponents()
        {
            if (musicSource != null)
            {
                musicSource.Stop();
                musicSource.enabled = false;
            }

            if (sound2DSource != null)
            {
                sound2DSource.Stop();
                sound2DSource.enabled = false;
            }

            if (sound3DSources != null)
            {
                for (int index = 0; index < SpatialSourceCapacity; index++)
                {
                    AudioSource source = sound3DSources[index];
                    if (source != null)
                    {
                        source.Stop();
                        source.enabled = false;
                    }
                }
            }

            if (manageAudioListener && audioListener != null)
            {
                audioListener.enabled = false;
            }
        }

        /// <summary>幂等停止播放、取消请求并释放所有由本组件持有的 ResourceHandle。</summary>
        private void Shutdown()
        {
            if (!initialized && activeInstance != this)
            {
                return;
            }

            initialized = false;
            if (activeInstance == this)
            {
                activeInstance = null;
            }

            musicRequestVersion++;
            playbackCancellation?.Cancel();
            playbackCancellation?.Dispose();
            playbackCancellation = null;
            if (musicSource != null)
            {
                musicSource.Stop();
                musicSource.clip = null;
            }

            if (sound2DSource != null)
            {
                sound2DSource.Stop();
            }

            if (sound3DSources != null)
            {
                for (int index = 0; index < SpatialSourceCapacity; index++)
                {
                    AudioSource source = sound3DSources[index];
                    if (source != null)
                    {
                        source.Stop();
                        source.clip = null;
                    }
                }
            }

            musicPaused = false;
            foreach (Task<ResourceHandle<AudioClip>> loadTask in audioClips.Values)
            {
                if (loadTask.Status == TaskStatus.RanToCompletion)
                {
                    loadTask.Result?.Dispose();
                }
            }

            audioClips.Clear();
            sound2DPlaybackFrames.Clear();
            sound3DPlaybackFrames.Clear();
        }

        /// <summary>在每次 Play Session 开始时清除旧静态引用，兼容关闭 Domain Reload 的编辑器配置。</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            activeInstance = null;
        }

        /// <summary>异步加载后切换并播放音乐，只执行最新请求；重复请求正在播放或暂停的同一首、同一循环设置时保留进度。</summary>
        /// <param name="path">ResourceManager 可解析的大小写敏感资源地址，例如 Audio/music；允许为 null 或空白，此时不播放。</param>
        /// <param name="loop">是否循环播放，默认开启。</param>
        /// <returns>完成加载并播放或保留同一首音乐时返回 true；未启动、加载失败、停止或请求被替代时返回 false。</returns>
        public async Task<bool> PlayMusic(string path, bool loop = true)
        {
            if (!IsStarted || string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            int requestVersion = ++musicRequestVersion;
            CancellationToken cancellationToken = playbackCancellation.Token;
            AudioClip clip = await GetClipAsync(path, cancellationToken);
            if (cancellationToken.IsCancellationRequested || !IsStarted ||
                requestVersion != musicRequestVersion || clip == null)
            {
                return false;
            }

            if (musicSource.clip == clip && musicSource.loop == loop &&
                (musicSource.isPlaying || musicPaused))
            {
                return true;
            }

            musicSource.Stop();
            musicSource.clip = clip;
            musicSource.loop = loop;
            musicPaused = false;
            musicSource.Play();
            return true;
        }

        /// <summary>将音频片段加载到当前音频会话的缓存，供后续播放复用。</summary>
        /// <param name="address">区分大小写的资源地址；为 null 或空白时返回 false。</param>
        /// <returns>成功缓存可播放片段时返回 true；未启动、加载失败或停用时返回 false。</returns>
        public async Task<bool> PreloadClipAsync(string address)
        {
            if (!IsStarted || string.IsNullOrWhiteSpace(address)) return false;
            CancellationToken cancellationToken = playbackCancellation.Token;
            AudioClip clip = await GetClipAsync(address, cancellationToken);
            return IsStarted && !cancellationToken.IsCancellationRequested && clip != null;
        }

        /// <summary>异步加载后在固定二维源上叠加播放一次音效，可按地址合并同帧播放。</summary>
        /// <param name="path">ResourceManager 可解析的大小写敏感资源地址，例如 Audio/click；允许为 null 或空白，此时不播放。</param>
        /// <param name="oncePerFrame">是否将启用此选项的同地址请求限制为每帧最多播放一次；在加载完成后判定，避免异步等待的请求集中叠加，默认关闭。</param>
        /// <returns>完成加载且已提交播放时返回 true；同帧重复被合并、未启动、加载失败或等待期间组件停用时返回 false。</returns>
        public async Task<bool> PlaySound2D(string path, bool oncePerFrame = false)
        {
            if (!IsStarted)
            {
                return false;
            }

            CancellationToken cancellationToken = playbackCancellation.Token;
            AudioClip clip = await GetClipAsync(path, cancellationToken);
            if (cancellationToken.IsCancellationRequested || !IsStarted || clip == null)
            {
                return false;
            }

            if (oncePerFrame)
            {
                int frame = Time.frameCount;
                if (sound2DPlaybackFrames.TryGetValue(path, out int previousFrame) && previousFrame == frame)
                {
                    return false;
                }

                sound2DPlaybackFrames[path] = frame;
            }

            sound2DSource.PlayOneShot(clip);
            return true;
        }

        /// <summary>异步加载后从固定池中取得一个空闲发声器，在指定世界坐标完整播放一次三维音效。</summary>
        /// <param name="path">ResourceManager 可解析的大小写敏感资源地址，例如 Audio/boom；允许为 null 或空白，此时不播放。</param>
        /// <param name="worldPosition">发声器播放期间保持不变的有限世界坐标，单位为 Unity 世界单位。</param>
        /// <param name="oncePerFrame">是否将三维维度内同地址请求限制为每帧最多成功播放一次；默认关闭。</param>
        /// <returns>成功占用空闲池槽并开始播放时返回 true；地址、坐标、加载、生命周期或池容量不满足时返回 false。</returns>
        public async Task<bool> PlaySound3D(
            string path,
            Vector3 worldPosition,
            bool oncePerFrame = false)
        {
            if (SpatialSourceCapacity == 0 || !IsStarted || !IsFinite(worldPosition))
            {
                return false;
            }

            CancellationToken cancellationToken = playbackCancellation.Token;
            AudioClip clip = await GetClipAsync(path, cancellationToken);
            if (cancellationToken.IsCancellationRequested || !IsStarted || clip == null)
            {
                return false;
            }

            int frame = Time.frameCount;
            if (oncePerFrame &&
                sound3DPlaybackFrames.TryGetValue(path, out int previousFrame) &&
                previousFrame == frame)
            {
                return false;
            }

            AudioSource source = FindAvailableSpatialSource();
            if (source == null)
            {
                return false;
            }

            source.transform.position = worldPosition;
            source.clip = clip;
            source.Play();
            if (oncePerFrame)
            {
                sound3DPlaybackFrames[path] = frame;
            }

            return true;
        }

        /// <summary>按固定数组顺序查找当前没有播放声音的三维发声器，不停止或复用仍在播放的池槽。</summary>
        /// <returns>第一个空闲三维 AudioSource；池为空或没有空闲槽时返回 <see langword="null"/>。</returns>
        private AudioSource FindAvailableSpatialSource()
        {
            for (int index = 0; index < SpatialSourceCapacity; index++)
            {
                AudioSource source = sound3DSources[index];
                if (!source.isPlaying)
                {
                    source.clip = null;
                    return source;
                }
            }

            return null;
        }

        /// <summary>暂停正在播放的音乐并保留进度；不影响音效。</summary>
        public void PauseMusic()
        {
            if (musicSource != null && musicSource.isPlaying)
            {
                musicSource.Pause();
                musicPaused = true;
            }
        }

        /// <summary>从原进度恢复由 PauseMusic 暂停的音乐；不会重新开始已停止或结束的音乐。</summary>
        public void ResumeMusic()
        {
            if (musicSource != null && musicPaused)
            {
                musicSource.UnPause();
                musicPaused = false;
            }
        }

        /// <summary>使待播放的音乐请求失效，停止音乐并清除播放源的音频引用；后续播放同一首时从头开始。</summary>
        public void StopMusic()
        {
            musicRequestVersion++;
            if (musicSource != null)
            {
                musicSource.Stop();
                musicSource.clip = null;
            }

            musicPaused = false;
        }

        /// <summary>设置当前和后续音乐的音量；播放源存在时立即同步其音量。</summary>
        /// <param name="volume">线性音量，限制到 0 到 1；0 表示静音，1 表示原音量。</param>
        public void SetMusicVolume(float volume)
        {
            MusicVolume = Mathf.Clamp01(volume);
            if (musicSource != null)
            {
                musicSource.volume = MusicVolume;
            }
        }

        /// <summary>设置当前和后续音效的音量；播放源存在时立即同步其音量。</summary>
        /// <param name="volume">线性音量，限制到 0 到 1；0 表示静音，1 表示原音量。</param>
        public void SetSoundVolume(float volume)
        {
            SoundVolume = Mathf.Clamp01(volume);
            if (sound2DSource != null)
            {
                sound2DSource.volume = SoundVolume;
            }

            if (sound3DSources != null)
            {
                for (int index = 0; index < SpatialSourceCapacity; index++)
                {
                    AudioSource source = sound3DSources[index];
                    if (source != null)
                    {
                        source.volume = SoundVolume;
                    }
                }
            }
        }

        /// <summary>检查世界坐标的三个分量均可用于设置 Unity Transform。</summary>
        /// <param name="value">待检查的世界坐标。</param>
        /// <returns>三个分量均不是 NaN 或无穷大时返回 <see langword="true"/>。</returns>
        private static bool IsFinite(Vector3 value)
        {
            return !float.IsNaN(value.x) && !float.IsInfinity(value.x) &&
                !float.IsNaN(value.y) && !float.IsInfinity(value.y) &&
                !float.IsNaN(value.z) && !float.IsInfinity(value.z);
        }

        /// <summary>检查距离配置是否为有限正数。</summary>
        /// <param name="value">待检查的距离，单位为 Unity 世界单位。</param>
        /// <returns>数值有限且大于零时返回 <see langword="true"/>。</returns>
        private static bool IsFinitePositive(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value) && value > 0f;
        }

        /// <summary>共享同一地址的异步加载和资源占用，仅在当前启动周期仍有效时返回音频。</summary>
        /// <param name="path">ResourceManager 可解析的资源地址；允许为 null 或空白，此时不加载。</param>
        /// <param name="cancellationToken">所属启用周期的取消标记；组件停用时取消等待并禁止访问旧句柄。</param>
        /// <returns>成功时返回组件持有的 AudioClip；路径为空、加载失败或组件已停用时返回 null。</returns>
        private async Task<AudioClip> GetClipAsync(string path, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            Task<ResourceHandle<AudioClip>> loadTask;
            if (!audioClips.TryGetValue(path, out loadTask))
            {
                loadTask = LoadClipAsync(path, cancellationToken);
                audioClips.Add(path, loadTask);
            }

            ResourceHandle<AudioClip> handle = await loadTask;
            return cancellationToken.IsCancellationRequested || handle == null || handle.IsReleased
                ? null
                : handle.Asset;
        }

        /// <summary>通过 ResourceManager 取得一次音频占用；加载失败转换为空值，停止后迟到的句柄立即归还。</summary>
        /// <param name="path">非空且大小写敏感的资源地址。</param>
        /// <param name="cancellationToken">所属启动周期的取消标记，只取消本组件等待，不中断底层共享加载。</param>
        /// <returns>由组件缓存并在停用时归还的资源句柄；加载失败或已取消时返回 null。</returns>
        private async Task<ResourceHandle<AudioClip>> LoadClipAsync(
            string path, CancellationToken cancellationToken)
        {
            try
            {
                ResourceHandle<AudioClip> handle =
                    await ResourceManager.Instance.GetAssetAsync<AudioClip>(path, cancellationToken);
                if (cancellationToken.IsCancellationRequested)
                {
                    handle.Dispose();
                    return null;
                }

                return handle;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception exception)
            {
                if (!cancellationToken.IsCancellationRequested && CoreLog.IsEnabled(LogCategory.Audio))
                {
                    CoreLog.Warning(LogCategory.Audio,
                        $"[AudioManager] AudioClip load failed: '{path}'. {exception.Message}");
                }

                return null;
            }
        }
    }
}
