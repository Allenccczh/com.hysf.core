using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Core.Logging;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Core.Audio.Tests.EditMode
{
    public sealed class AudioManagerEditModeTests
    {
        private readonly List<GameObject> roots = new List<GameObject>();
        private LogConfig config;

        [SetUp]
        public void SetUp()
        {
            config = LogConfig.CreateRuntimeDefault();
            CoreLog.Configure(config);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject root in roots)
            {
                InvokeLifecycle(root.GetComponent<AudioManager>(), "OnDestroy");
                Object.DestroyImmediate(root);
            }

            roots.Clear();
            CoreLog.Configure(null);
            Object.DestroyImmediate(config);
        }

        [Test]
        public void AutoCreate_2DOnlyReusesSourceAndSkipsSpatialPlayback()
        {
            AudioManager manager = CreateManager(poolSize: 0);
            AudioSource existing = manager.gameObject.AddComponent<AudioSource>();

            InvokeLifecycle(manager, "Awake");

            Assert.That(AudioManager.Instance, Is.SameAs(manager));
            AudioSource[] sources = manager.GetComponents<AudioSource>();
            Assert.That(sources, Has.Length.EqualTo(2));
            Assert.That(sources, Does.Contain(existing));
            Assert.That(sources.All(source => source.spatialBlend == 0f && !source.playOnAwake), Is.True);
            AudioListener listener = manager.GetComponentInChildren<AudioListener>();
            Assert.That(listener, Is.Not.Null);
            Assert.That(listener.transform.parent, Is.SameAs(manager.transform));
            Assert.That(listener.GetComponent<AutoAudioListenerFollower>(), Is.Not.Null);
            Assert.That(manager.SpatialSourceCapacity, Is.Zero);
            Assert.That(manager.transform.Find("Sound3DPool"), Is.Null);
            Task<bool> playback = manager.PlaySound3D("unconfigured-address", Vector3.zero);
            Assert.That(playback.IsCompleted, Is.True);
            Assert.That(playback.GetAwaiter().GetResult(), Is.False);
        }

        [Test]
        public void AutoCreate_SpatialPoolPreservesExistingSourcesAcrossReenable()
        {
            AudioManager manager = CreateManager(poolSize: 4);
            Transform pool = new GameObject("Sound3DPool").transform;
            pool.SetParent(manager.transform, false);
            GameObject boundNode = new GameObject("BoundSource");
            boundNode.transform.SetParent(manager.transform, false);
            AudioSource bound = boundNode.AddComponent<AudioSource>();
            GameObject poolNode = new GameObject("Sound3D_00");
            poolNode.transform.SetParent(pool, false);
            AudioSource reusable = poolNode.AddComponent<AudioSource>();
            var serialized = new SerializedObject(manager);
            SerializedProperty sources = serialized.FindProperty("sound3DSources");
            sources.arraySize = 2;
            sources.GetArrayElementAtIndex(0).objectReferenceValue = bound;
            sources.GetArrayElementAtIndex(1).objectReferenceValue = bound;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            InvokeLifecycle(manager, "Awake");

            AudioSource[] spatial = GetChildSources(manager);
            Assert.That(manager.SpatialSourceCapacity, Is.EqualTo(4));
            Assert.That(spatial, Has.Length.EqualTo(4));
            Assert.That(spatial, Does.Contain(bound));
            Assert.That(spatial, Does.Contain(reusable));
            Assert.That(spatial.Select(source => source.transform).Distinct().Count(), Is.EqualTo(4));
            Assert.That(spatial.All(source => source.spatialBlend == 1f && !source.playOnAwake), Is.True);
            int transformCount = manager.GetComponentsInChildren<Transform>().Length;

            manager.enabled = false;
            InvokeLifecycle(manager, "OnDisable");
            Assert.That(AudioManager.TryGetInstance(out _), Is.False);
            manager.enabled = true;
            InvokeLifecycle(manager, "OnEnable");

            Assert.That(AudioManager.Instance, Is.SameAs(manager));
            CollectionAssert.AreEquivalent(spatial, GetChildSources(manager));
            Assert.That(manager.GetComponents<AudioSource>(), Has.Length.EqualTo(2));
            Assert.That(manager.GetComponentsInChildren<Transform>(), Has.Length.EqualTo(transformCount));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ExternalListenerMode_DoesNotCreateOrRequireListener(bool autoCreate)
        {
            AudioManager manager = CreateManager(poolSize: 0, autoCreate: autoCreate, manageListener: false);
            if (!autoCreate)
            {
                var serialized = new SerializedObject(manager);
                serialized.FindProperty("musicSource").objectReferenceValue = manager.gameObject.AddComponent<AudioSource>();
                serialized.FindProperty("sound2DSource").objectReferenceValue = manager.gameObject.AddComponent<AudioSource>();
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            InvokeLifecycle(manager, "Awake");

            Assert.That(manager.IsStarted, Is.True);
            Assert.That(manager.GetComponentInChildren<AudioListener>(), Is.Null);
        }

        [Test]
        public void ManualMode_RejectsMissingReferences()
        {
            AudioManager manager = CreateManager(poolSize: 0, autoCreate: false);

            Assert.Throws<InvalidOperationException>(() => InvokeLifecycle(manager, "Awake"));
            Assert.That(manager.GetComponents<AudioSource>(), Is.Empty);
            Assert.That(AudioManager.TryGetInstance(out _), Is.False);
        }

        [Test]
        public void Volumes_ClampAndUpdateAllPlaybackSources()
        {
            AudioManager manager = CreateManager(poolSize: 2, manageListener: false);
            InvokeLifecycle(manager, "Awake");
            var serialized = new SerializedObject(manager);
            var music = (AudioSource)serialized.FindProperty("musicSource").objectReferenceValue;
            var sound = (AudioSource)serialized.FindProperty("sound2DSource").objectReferenceValue;

            manager.SetMusicVolume(-1f);
            manager.SetSoundVolume(2f);
            Assert.That(manager.MusicVolume, Is.Zero);
            Assert.That(manager.SoundVolume, Is.EqualTo(1f));
            Assert.That(music.volume, Is.Zero);

            manager.SetMusicVolume(2f);
            manager.SetSoundVolume(-1f);
            Assert.That(manager.MusicVolume, Is.EqualTo(1f));
            Assert.That(manager.SoundVolume, Is.Zero);
            Assert.That(music.volume, Is.EqualTo(1f));
            Assert.That(sound.volume, Is.Zero);
            Assert.That(GetChildSources(manager).All(source => source.volume == 0f), Is.True);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void Duplicate_DisablesItselfAndUsesAudioLogCategory(bool audioLogging)
        {
            config.SetEnabled(LogCategory.Audio, audioLogging);
            AudioManager original = CreateManager(poolSize: 0, manageListener: false);
            InvokeLifecycle(original, "Awake");
            AudioManager duplicate = CreateManager(poolSize: 0, manageListener: false);

            if (audioLogging)
            {
                LogAssert.Expect(LogType.Warning,
                    "[AudioManager] Duplicate AudioManager was disabled. Keep only one active AudioManager.");
            }

            InvokeLifecycle(duplicate, "Awake");

            Assert.That(duplicate.enabled, Is.False);
            Assert.That(duplicate.GetComponents<AudioSource>(), Is.Empty);
            Assert.That(AudioManager.Instance, Is.SameAs(original));
            LogAssert.NoUnexpectedReceived();
        }

        private AudioManager CreateManager(int poolSize, bool autoCreate = true, bool manageListener = true)
        {
            var root = new GameObject("AudioManager Test");
            roots.Add(root);
            AudioManager manager = root.AddComponent<AudioManager>();
            var serialized = new SerializedObject(manager);
            serialized.FindProperty("sound3DPoolSize").intValue = poolSize;
            serialized.FindProperty("autoCreateMissingComponents").boolValue = autoCreate;
            serialized.FindProperty("manageAudioListener").boolValue = manageListener;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return manager;
        }

        private static AudioSource[] GetChildSources(AudioManager manager) =>
            manager.GetComponentsInChildren<AudioSource>().Where(source => source.gameObject != manager.gameObject).ToArray();

        // 普通 MonoBehaviour 在 Edit Mode 中需要显式调用运行时生命周期。
        private static void InvokeLifecycle(AudioManager manager, string methodName)
        {
            MethodInfo method = typeof(AudioManager).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            method.Invoke(manager, BindingFlags.DoNotWrapExceptions, null, null, null);
        }
    }
}
