using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Core.Logging;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.SceneManagement;
using UnityEngine.U2D;
using Object = UnityEngine.Object;

namespace Core.Resources
{
    /// <summary>
    /// 封装项目对 Unity Addressables 初始化、Asset 与 Single 场景句柄的唯一底层访问。
    /// 仅供 ResourceManager 调用，业务程序集不能绕过管理器获得或释放资源。
    /// </summary>
    internal static class ResourceLoader
    {
        /// <summary>按资源对象引用保存每次成功加载对应的来源信息和确切 Addressables 句柄。</summary>
        private static readonly Dictionary<Object, Stack<ResourceLoaderHandleRecord>> HandlesByAsset =
            new Dictionary<Object, Stack<ResourceLoaderHandleRecord>>(
                ReferenceEqualityComparer<Object>.Instance);

        /// <summary>按场景身份保存成功激活场景对应的地址和确切 Addressables 句柄。</summary>
        private static readonly Dictionary<Scene, ResourceLoaderSceneRecord> HandlesByScene =
            new Dictionary<Scene, ResourceLoaderSceneRecord>();

        /// <summary>初始化 Addressables 并在完成后释放初始化操作句柄，不改变已初始化的全局运行时状态。</summary>
        /// <returns>Addressables 完成初始化后的任务。</returns>
        internal static async Task InitializeAsync()
        {
            if (CoreLog.IsEnabled(LogCategory.Resource))
            {
                CoreLog.Log(LogCategory.Resource, "[ResourceLoader] InitializeStarted.");
            }

            AsyncOperationHandle<IResourceLocator> operation = default(AsyncOperationHandle<IResourceLocator>);
            try
            {
                operation = Addressables.InitializeAsync(false);
                IResourceLocator locator = await operation.Task;
                if (operation.Status != AsyncOperationStatus.Succeeded || locator == null)
                {
                    throw operation.OperationException ??
                        new InvalidOperationException("Addressables initialization returned no resource locator.");
                }

                if (CoreLog.IsEnabled(LogCategory.Resource))
                {
                    CoreLog.Log(
                        LogCategory.Resource,
                        $"[ResourceLoader] InitializeSucceeded locator='{locator.LocatorId}'.");
                }
            }
            catch (Exception exception)
            {
                CoreLog.Error(
                    LogCategory.Resource,
                    new InvalidOperationException(
                        $"[ResourceLoader] InitializeFailed.\n{exception}"));
                throw;
            }
            finally
            {
                if (operation.IsValid())
                {
                    Addressables.Release(operation);
                }
            }
        }

        /// <summary>异步加载指定地址和类型的原始资源，记录对称释放句柄，并按配置报告底层加载结果。</summary>
        /// <typeparam name="T">资源的 Unity 对象类型。</typeparam>
        /// <param name="address">Addressables 地址；不能为空或只包含空白。</param>
        /// <returns>表示原始资源加载结果的任务。</returns>
        /// <exception cref="ArgumentException">地址为空或只包含空白时抛出。</exception>
        internal static Task<T> LoadAsync<T>(string address)
            where T : Object
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                throw new ArgumentException("Resource address cannot be empty.", nameof(address));
            }

            if (CoreLog.IsEnabled(LogCategory.Resource))
            {
                CoreLog.Log(
                    LogCategory.Resource,
                    $"[ResourceLoader] LoadStarted address='{address}' type='{typeof(T).FullName}'.");
            }

            AsyncOperationHandle<T> operation = Addressables.LoadAssetAsync<T>(address);
            TaskCompletionSource<T> completion = new TaskCompletionSource<T>();
            operation.Completed += completedOperation =>
            {
                if (completedOperation.Status != AsyncOperationStatus.Succeeded || completedOperation.Result == null)
                {
                    Exception failure = completedOperation.OperationException ??
                        new InvalidOperationException(
                            $"Addressables returned no '{typeof(T).FullName}' asset for address '{address}'.");
                    if (completedOperation.IsValid())
                    {
                        Addressables.Release(completedOperation);
                    }

                    CoreLog.Error(
                        LogCategory.Resource,
                        new InvalidOperationException(
                            $"[ResourceLoader] LoadFailed address='{address}' " +
                            $"type='{typeof(T).FullName}'.\n{failure}"));
                    completion.TrySetException(failure);
                    return;
                }

                ResourceLoaderHandleRecord record = new ResourceLoaderHandleRecord(
                    address,
                    typeof(T),
                    completedOperation.Result.name,
                    completedOperation.Result.GetInstanceID(),
                    completedOperation);
                Stack<ResourceLoaderHandleRecord> handles;
                if (!HandlesByAsset.TryGetValue(completedOperation.Result, out handles))
                {
                    handles = new Stack<ResourceLoaderHandleRecord>();
                    HandlesByAsset.Add(completedOperation.Result, handles);
                }

                handles.Push(record);
                if (CoreLog.IsEnabled(LogCategory.Resource))
                {
                    CoreLog.Log(
                        LogCategory.Resource,
                        $"[ResourceLoader] LoadSucceeded address='{record.Address}' " +
                        $"type='{record.AssetType.FullName}' assetName='{record.AssetName}' " +
                        $"instanceId={record.AssetInstanceId} assetHandleCount={handles.Count} " +
                        $"trackedAssets={HandlesByAsset.Count}.");
                }

                completion.TrySetResult(completedOperation.Result);
            };
            return completion.Task;
        }

        /// <summary>异步加载 GameObject 类型的 Prefab 原始资源。</summary>
        /// <param name="address">Addressables 地址；不能为空或只包含空白。</param>
        /// <returns>表示 Prefab 加载结果的任务。</returns>
        internal static Task<GameObject> LoadPrefabAsync(string address)
        {
            return LoadAsync<GameObject>(address);
        }

        /// <summary>异步加载 Sprite 原始资源。</summary>
        /// <param name="address">Addressables 地址；不能为空或只包含空白。</param>
        /// <returns>表示 Sprite 加载结果的任务。</returns>
        internal static Task<Sprite> LoadSpriteAsync(string address)
        {
            return LoadAsync<Sprite>(address);
        }

        /// <summary>异步加载 Texture2D 原始资源。</summary>
        /// <param name="address">Addressables 地址；不能为空或只包含空白。</param>
        /// <returns>表示纹理加载结果的任务。</returns>
        internal static Task<Texture2D> LoadTexture2DAsync(string address)
        {
            return LoadAsync<Texture2D>(address);
        }

        /// <summary>异步加载 Material 原始资源。</summary>
        /// <param name="address">Addressables 地址；不能为空或只包含空白。</param>
        /// <returns>表示材质加载结果的任务。</returns>
        internal static Task<Material> LoadMaterialAsync(string address)
        {
            return LoadAsync<Material>(address);
        }

        /// <summary>异步加载 AudioClip 原始资源。</summary>
        /// <param name="address">Addressables 地址；不能为空或只包含空白。</param>
        /// <returns>表示音频加载结果的任务。</returns>
        internal static Task<AudioClip> LoadAudioClipAsync(string address)
        {
            return LoadAsync<AudioClip>(address);
        }

        /// <summary>异步加载 AnimationClip 原始资源。</summary>
        /// <param name="address">Addressables 地址；不能为空或只包含空白。</param>
        /// <returns>表示动画加载结果的任务。</returns>
        internal static Task<AnimationClip> LoadAnimationClipAsync(string address)
        {
            return LoadAsync<AnimationClip>(address);
        }

        /// <summary>异步加载 SpriteAtlas 原始资源。</summary>
        /// <param name="address">Addressables 地址；不能为空或只包含空白。</param>
        /// <returns>表示图集加载结果的任务。</returns>
        internal static Task<SpriteAtlas> LoadSpriteAtlasAsync(string address)
        {
            return LoadAsync<SpriteAtlas>(address);
        }

        /// <summary>
        /// 准备场景依赖并按显式激活请求加载 Single 场景；取消准备不占用Unity未激活场景队列。
        /// </summary>
        /// <param name="address">Addressables 场景地址；不能为空或只包含空白。</param>
        /// <param name="cancellationToken">在场景激活提交前取消加载的标记；激活提交后不再中断切换。</param>
        /// <param name="preparation">可选的依赖准备占用；非空时依赖就绪后等待独立切换命令提交场景加载。</param>
        /// <returns>成功激活且由本适配器持有句柄的场景。</returns>
        /// <exception cref="ArgumentException">地址为空或只包含空白时抛出。</exception>
        internal static async Task<Scene> LoadSceneAsync(
            string address,
            CancellationToken cancellationToken,
            ScenePreloadHandle preparation = null)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                throw new ArgumentException("Scene address cannot be empty.", nameof(address));
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (CoreLog.IsEnabled(LogCategory.Resource))
            {
                CoreLog.Log(
                    LogCategory.Resource,
                    $"[ResourceLoader] SceneLoadStarted address='{address}' mode=Single.");
            }

            AsyncOperationHandle<SceneInstance> operation =
                default(AsyncOperationHandle<SceneInstance>);
            bool ownsOperation = false;
            bool activationCommitted = false;
            AsyncOperationHandle dependencies = default(AsyncOperationHandle);
            try
            {
                if (preparation != null)
                {
                    dependencies = Addressables.DownloadDependenciesAsync(address, false);
                    await WaitWithCancellationAsync(dependencies.Task, cancellationToken);
                    if (dependencies.Status != AsyncOperationStatus.Succeeded)
                    {
                        throw dependencies.OperationException ?? new InvalidOperationException(
                            $"Addressables failed to prepare scene dependencies '{address}'.");
                    }
                    await preparation.WaitForActivationAsync(cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();
                operation = Addressables.LoadSceneAsync(address, LoadSceneMode.Single, true);
                ownsOperation = true;
                activationCommitted = true;
                SceneInstance sceneInstance = await operation.Task;
                if (operation.Status != AsyncOperationStatus.Succeeded)
                {
                    throw operation.OperationException ?? new InvalidOperationException(
                        $"Addressables failed to load scene '{address}'.");
                }

                Scene scene = sceneInstance.Scene;
                if (!scene.IsValid() || !scene.isLoaded)
                {
                    throw new InvalidOperationException(
                        $"Addressables activated no valid loaded scene for '{address}'.");
                }

                HandlesByScene.Add(
                    scene,
                    new ResourceLoaderSceneRecord(address, scene.name, operation));
                ownsOperation = false;
                if (CoreLog.IsEnabled(LogCategory.Resource))
                {
                    CoreLog.Log(
                        LogCategory.Resource,
                        $"[ResourceLoader] SceneLoadSucceeded address='{address}' " +
                        $"scene='{scene.name}' mode=Single trackedScenes={HandlesByScene.Count}.");
                }

                return scene;
            }
            catch (OperationCanceledException) when (!activationCommitted)
            {
                if (ownsOperation)
                {
                    await ReleasePendingSceneOperationAsync(operation, address, "Canceled");
                }

                if (CoreLog.IsEnabled(LogCategory.Resource))
                {
                    CoreLog.Warning(
                        LogCategory.Resource,
                        $"[ResourceLoader] SceneLoadCanceled address='{address}' mode=Single.");
                }

                throw;
            }
            catch (Exception exception)
            {
                if (ownsOperation)
                {
                    await ReleasePendingSceneOperationAsync(operation, address, "Failed");
                }

                CoreLog.Error(
                    LogCategory.Resource,
                    new InvalidOperationException(
                        $"[ResourceLoader] SceneLoadFailed address='{address}' mode=Single.\n" +
                        exception));
                throw;
            }
            finally
            {
                if (dependencies.IsValid())
                {
                    Addressables.Release(dependencies);
                }
            }
        }

        /// <summary>在 Unity 主线程上释放一次指定资源的确切加载句柄，并按配置报告释放结果。</summary>
        /// <param name="asset">要释放的原始资源；不允许为 null。</param>
        /// <exception cref="ArgumentNullException">资源引用为 null 时抛出。</exception>
        /// <exception cref="InvalidOperationException">资源不是由本入口加载或已经全部释放时抛出。</exception>
        internal static void Release(Object asset)
        {
            if (ReferenceEquals(asset, null))
            {
                ArgumentNullException exception = new ArgumentNullException(nameof(asset));
                CoreLog.Error(
                    LogCategory.Resource,
                    new InvalidOperationException(
                        $"[ResourceLoader] ReleaseFailed reason='NullAsset'.\n{exception}"));
                throw exception;
            }

            Stack<ResourceLoaderHandleRecord> handles;
            if (!HandlesByAsset.TryGetValue(asset, out handles) || handles.Count == 0)
            {
                InvalidOperationException exception = new InvalidOperationException(
                    "The asset is not owned by ResourceLoader or has already been fully released.");
                CoreLog.Error(
                    LogCategory.Resource,
                    new InvalidOperationException(
                        $"[ResourceLoader] ReleaseFailed type='{asset.GetType().FullName}' " +
                        $"instanceId={asset.GetInstanceID()} " +
                        $"reason='NotOwned'.\n{exception}"));
                throw exception;
            }

            ResourceLoaderHandleRecord record = handles.Pop();
            if (handles.Count == 0)
            {
                HandlesByAsset.Remove(asset);
            }

            try
            {
                Addressables.Release(record.Operation);
            }
            catch (Exception exception)
            {
                CoreLog.Error(
                    LogCategory.Resource,
                    new InvalidOperationException(
                        $"[ResourceLoader] ReleaseFailed address='{record.Address}' " +
                        $"type='{record.AssetType.FullName}' assetName='{record.AssetName}' " +
                        $"instanceId={record.AssetInstanceId}.\n{exception}"));
                throw;
            }

            if (CoreLog.IsEnabled(LogCategory.Resource))
            {
                CoreLog.Log(
                    LogCategory.Resource,
                    $"[ResourceLoader] ReleaseSucceeded address='{record.Address}' " +
                    $"type='{record.AssetType.FullName}' assetName='{record.AssetName}' " +
                    $"instanceId={record.AssetInstanceId} remainingAssetHandles={handles.Count} " +
                    $"trackedAssets={HandlesByAsset.Count}.");
            }
        }

        /// <summary>
        /// 释放一个成功场景加载的确切 Addressables 句柄；已卸载场景只回收句柄并记录观察结果。
        /// </summary>
        /// <param name="scene">要释放的受管理场景。</param>
        internal static void ReleaseScene(Scene scene)
        {
            ResourceLoaderSceneRecord record;
            if (!HandlesByScene.TryGetValue(scene, out record))
            {
                if (CoreLog.IsEnabled(LogCategory.Resource))
                {
                    CoreLog.Log(
                        LogCategory.Resource,
                        $"[ResourceLoader] SceneReleaseObserved scene='{GetSceneName(scene)}' " +
                        $"reason='NotTracked' trackedScenes={HandlesByScene.Count}.");
                }

                return;
            }

            HandlesByScene.Remove(scene);
            bool handleValid = record.Operation.IsValid();
            bool sceneLoaded = scene.IsValid() && scene.isLoaded;
            if (!handleValid || !sceneLoaded)
            {
                if (handleValid)
                {
                    Addressables.Release(record.Operation);
                }

                if (CoreLog.IsEnabled(LogCategory.Resource))
                {
                    CoreLog.Log(
                        LogCategory.Resource,
                        $"[ResourceLoader] SceneReleaseObserved address='{record.Address}' " +
                        $"scene='{record.SceneName}' handleValid={(handleValid ? "true" : "false")} " +
                        $"sceneLoaded={(sceneLoaded ? "true" : "false")} " +
                        $"trackedScenes={HandlesByScene.Count}.");
                }

                return;
            }

            AsyncOperationHandle<SceneInstance> releaseOperation =
                default(AsyncOperationHandle<SceneInstance>);
            try
            {
                releaseOperation = Addressables.UnloadSceneAsync(record.Operation, false);
                releaseOperation.Completed += completedOperation =>
                {
                    try
                    {
                        if (completedOperation.Status == AsyncOperationStatus.Succeeded)
                        {
                            if (CoreLog.IsEnabled(LogCategory.Resource))
                            {
                                CoreLog.Log(
                                    LogCategory.Resource,
                                    $"[ResourceLoader] SceneReleaseSucceeded " +
                                    $"address='{record.Address}' scene='{record.SceneName}' " +
                                    $"trackedScenes={HandlesByScene.Count}.");
                            }
                        }
                        else
                        {
                            Exception failure = completedOperation.OperationException ??
                                new InvalidOperationException(
                                    $"Addressables failed to unload scene '{record.SceneName}'.");
                            CoreLog.Error(
                                LogCategory.Resource,
                                new InvalidOperationException(
                                    $"[ResourceLoader] SceneReleaseFailed " +
                                    $"address='{record.Address}' scene='{record.SceneName}'.\n" +
                                    failure));
                        }
                    }
                    finally
                    {
                        if (completedOperation.IsValid())
                        {
                            Addressables.Release(completedOperation);
                        }
                    }
                };
            }
            catch (Exception exception)
            {
                if (releaseOperation.IsValid())
                {
                    Addressables.Release(releaseOperation);
                }

                if (record.Operation.IsValid())
                {
                    Addressables.Release(record.Operation);
                }

                CoreLog.Error(
                    LogCategory.Resource,
                    new InvalidOperationException(
                        $"[ResourceLoader] SceneReleaseFailed address='{record.Address}' " +
                        $"scene='{record.SceneName}'.\n{exception}"));
                throw;
            }
        }

        /// <summary>等待共享任务或取消标记；取消只结束当前等待，不直接操作底层任务。</summary>
        /// <typeparam name="T">共享任务的结果类型。</typeparam>
        /// <param name="sharedTask">要等待且不能直接取消的任务。</param>
        /// <param name="cancellationToken">只取消当前等待的标记。</param>
        /// <returns>共享任务成功完成时的结果。</returns>
        private static async Task<T> WaitWithCancellationAsync<T>(
            Task<T> sharedTask,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!cancellationToken.CanBeCanceled || sharedTask.IsCompleted)
            {
                return await sharedTask;
            }

            TaskCompletionSource<bool> cancellation = new TaskCompletionSource<bool>();
            using (cancellationToken.Register(() => cancellation.TrySetResult(true)))
            {
                Task completedTask = await Task.WhenAny(sharedTask, cancellation.Task);
                if (!ReferenceEquals(completedTask, sharedTask))
                {
                    throw new OperationCanceledException(cancellationToken);
                }
            }

            return await sharedTask;
        }

        /// <summary>等待 Unity 异步操作完成，且不在已提交的场景激活中途插入取消。</summary>
        /// <param name="operation">要等待的 Unity 异步操作；不允许为 null。</param>
        /// <returns>异步操作完成后的任务。</returns>
        private static Task WaitForUnityOperationAsync(AsyncOperation operation)
        {
            if (operation == null)
            {
                throw new ArgumentNullException(nameof(operation));
            }

            if (operation.isDone)
            {
                return Task.CompletedTask;
            }

            TaskCompletionSource<bool> completion = new TaskCompletionSource<bool>();
            operation.completed += ignored => completion.TrySetResult(true);
            return completion.Task;
        }

        /// <summary>释放尚未成为受管理场景的精确加载句柄，并完整等待 Addressables 清理链。</summary>
        /// <param name="operation">需要对称释放的场景加载句柄。</param>
        /// <param name="address">场景加载使用的 Addressables 地址。</param>
        /// <param name="reason">触发清理的稳定诊断原因。</param>
        /// <returns>底层卸载或句柄释放完成后的任务。</returns>
        private static async Task ReleasePendingSceneOperationAsync(
            AsyncOperationHandle<SceneInstance> operation,
            string address,
            string reason)
        {
            if (!operation.IsValid())
            {
                return;
            }

            if (operation.IsDone && operation.Status != AsyncOperationStatus.Succeeded)
            {
                Addressables.Release(operation);
                if (CoreLog.IsEnabled(LogCategory.Resource))
                {
                    CoreLog.Log(
                        LogCategory.Resource,
                        $"[ResourceLoader] SceneReleaseObserved address='{address}' " +
                        $"reason='{reason}' handleValid=true sceneLoaded=false " +
                        $"trackedScenes={HandlesByScene.Count}.");
                }

                return;
            }

            AsyncOperationHandle<SceneInstance> releaseOperation =
                default(AsyncOperationHandle<SceneInstance>);
            try
            {
                releaseOperation = Addressables.UnloadSceneAsync(operation, false);
                await releaseOperation.Task;
                if (releaseOperation.Status != AsyncOperationStatus.Succeeded)
                {
                    throw releaseOperation.OperationException ??
                        new InvalidOperationException(
                            $"Addressables failed to release pending scene '{address}'.");
                }

                if (CoreLog.IsEnabled(LogCategory.Resource))
                {
                    CoreLog.Log(
                        LogCategory.Resource,
                        $"[ResourceLoader] SceneReleaseSucceeded address='{address}' " +
                        $"scene='{GetSceneName(releaseOperation.Result.Scene)}' reason='{reason}' " +
                        $"trackedScenes={HandlesByScene.Count}.");
                }
            }
            catch (Exception exception)
            {
                if (operation.IsValid())
                {
                    Addressables.Release(operation);
                }

                CoreLog.Error(
                    LogCategory.Resource,
                    new InvalidOperationException(
                        $"[ResourceLoader] SceneReleaseFailed address='{address}' " +
                        $"reason='{reason}'.\n{exception}"));
            }
            finally
            {
                if (releaseOperation.IsValid())
                {
                    Addressables.Release(releaseOperation);
                }
            }
        }

        /// <summary>取得可安全写入诊断日志的场景名称，避免读取无效 Scene 的属性。</summary>
        /// <param name="scene">要描述的场景；允许为无效默认值。</param>
        /// <returns>有效场景的 Unity 名称；无效时返回固定占位文本。</returns>
        private static string GetSceneName(Scene scene)
        {
            return scene.IsValid() ? scene.name : "<invalid>";
        }

        /// <summary>保存一次原始资源加载的来源、资源身份和对称释放所需句柄。</summary>
        private sealed class ResourceLoaderHandleRecord
        {
            /// <summary>初始化一次成功原始加载的完整释放记录。</summary>
            /// <param name="address">发起加载时使用的 Addressables 地址。</param>
            /// <param name="assetType">发起加载时请求的精确资源类型。</param>
            /// <param name="assetName">成功返回资源的 Unity 名称。</param>
            /// <param name="assetInstanceId">成功返回资源的 Unity Instance ID。</param>
            /// <param name="operation">对称释放本次加载所需的确切 Addressables 句柄。</param>
            public ResourceLoaderHandleRecord(
                string address,
                Type assetType,
                string assetName,
                int assetInstanceId,
                AsyncOperationHandle operation)
            {
                Address = address;
                AssetType = assetType;
                AssetName = assetName;
                AssetInstanceId = assetInstanceId;
                Operation = operation;
            }

            /// <summary>取得发起加载时使用的 Addressables 地址。</summary>
            public string Address { get; }

            /// <summary>取得发起加载时请求的精确资源类型。</summary>
            public Type AssetType { get; }

            /// <summary>取得成功返回资源的 Unity 名称。</summary>
            public string AssetName { get; }

            /// <summary>取得成功返回资源的 Unity Instance ID。</summary>
            public int AssetInstanceId { get; }

            /// <summary>取得对称释放本次加载所需的确切 Addressables 句柄。</summary>
            public AsyncOperationHandle Operation { get; }
        }

        /// <summary>保存一个已激活场景的来源身份和对称释放所需确切句柄。</summary>
        private sealed class ResourceLoaderSceneRecord
        {
            /// <summary>初始化一个受管理场景句柄记录。</summary>
            /// <param name="address">加载场景使用的 Addressables 地址。</param>
            /// <param name="sceneName">成功激活场景的 Unity 名称。</param>
            /// <param name="operation">对称卸载场景和释放依赖所需的确切句柄。</param>
            public ResourceLoaderSceneRecord(
                string address,
                string sceneName,
                AsyncOperationHandle<SceneInstance> operation)
            {
                Address = address;
                SceneName = sceneName;
                Operation = operation;
            }

            /// <summary>取得加载场景使用的 Addressables 地址。</summary>
            public string Address { get; }

            /// <summary>取得成功激活场景的 Unity 名称。</summary>
            public string SceneName { get; }

            /// <summary>取得对称卸载场景和释放依赖所需的确切句柄。</summary>
            public AsyncOperationHandle<SceneInstance> Operation { get; }
        }
    }

    /// <summary>按对象引用而不是重载相等语义比较引用类型实例。</summary>
    /// <typeparam name="T">要按引用比较的引用类型。</typeparam>
    internal sealed class ReferenceEqualityComparer<T> : IEqualityComparer<T>
        where T : class
    {
        /// <summary>保存比较器的共享实例。</summary>
        public static readonly ReferenceEqualityComparer<T> Instance = new ReferenceEqualityComparer<T>();

        /// <summary>阻止外部创建无状态比较器的重复实例。</summary>
        private ReferenceEqualityComparer()
        {
        }

        /// <summary>判断两个引用是否指向同一实例。</summary>
        /// <param name="x">第一个引用；允许为 null。</param>
        /// <param name="y">第二个引用；允许为 null。</param>
        /// <returns>两个引用相同时返回 true。</returns>
        public bool Equals(T x, T y)
        {
            return ReferenceEquals(x, y);
        }

        /// <summary>取得不受类型重载影响的引用哈希码。</summary>
        /// <param name="obj">要计算哈希码的引用；不允许为 null。</param>
        /// <returns>对象引用的运行时哈希码。</returns>
        public int GetHashCode(T obj)
        {
            return RuntimeHelpers.GetHashCode(obj);
        }
    }
}
