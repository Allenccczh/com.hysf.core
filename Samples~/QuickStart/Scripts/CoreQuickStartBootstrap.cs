using System;
using System.Threading;
using System.Threading.Tasks;
using Core.Common.Commands;
using Core.Common.Modules;
using Core.Logging;
using Core.Platform;
using Core.Resources;
using UnityEngine;

namespace Hysf.Core.Samples.QuickStart
{
    /// <summary>在示例场景配置日志并驱动 Core 模块。</summary>
    [DefaultExecutionOrder(-10000)]
    public sealed class CoreQuickStartBootstrap : MonoBehaviour
    {
        [SerializeField, Tooltip("示例使用的日志配置；未指定时创建运行时默认配置。")]
        private LogConfig logConfig;

        [SerializeField, Tooltip("仅在工程已配置 Addressables 时开启。")]
        private bool initializeAddressables;

        [SerializeField, Tooltip("启用平台初始化示例；小游戏渠道需要先接入对应 SDK。")]
        private bool initializePlatform;

        [SerializeField, Min(1), Tooltip("仅用于编辑器、Windows 和普通 WebGL 预览。")]
        private int previewGameId = QuickStartAppConfigs.MainGameId;

        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private LogConfig runtimeLogConfig;
        private ModuleManager modules;

        private void Awake()
        {
            if (logConfig == null)
            {
                runtimeLogConfig = LogConfig.CreateRuntimeDefault();
            }

            CoreLog.Configure(logConfig != null ? logConfig : runtimeLogConfig);
            _ = CommandScheduler.Instance;
            ModuleManager manager = ModuleManager.Instance;
            manager.Start();
            modules = manager;

            if (initializePlatform)
            {
                try
                {
#if UNITY_EDITOR || UNITY_STANDALONE_WIN || (UNITY_WEBGL && !MINIGAME_SUBPLATFORM_WEIXIN && !MINIGAME_SUBPLATFORM_DOUYIN)
                    Task task = PlatformManager.initializeAsync(QuickStartAppConfigs.Resolve, fallbackGameID: previewGameId);
#else
                    Task task = PlatformManager.initializeAsync(QuickStartAppConfigs.Resolve);
#endif
                    _ = ObservePlatformInitializationAsync(task, lifetime.Token);
                }
                catch (Exception exception)
                {
                    CoreLog.Error("QuickStart", exception, this);
                }
            }
        }

        private async void Start()
        {
            CancellationToken cancellationToken = lifetime.Token;
            try
            {
                if (initializeAddressables)
                {
                    await ResourceManager.Instance.InitializeAsync(cancellationToken);
                }
            }
            catch (Exception exception)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    CoreLog.Error("QuickStart", exception, this);
                }
            }
        }

        private async Task ObservePlatformInitializationAsync(Task task, CancellationToken cancellationToken)
        {
            try
            {
                await task;
            }
            catch (Exception exception)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    CoreLog.Error("QuickStart", exception, this);
                }
            }
        }

        private void Update()
        {
            modules?.Tick(Time.deltaTime);
        }

        private void OnDestroy()
        {
            lifetime.Cancel();
            lifetime.Dispose();
            try
            {
                modules?.Stop();
            }
            finally
            {
                if (runtimeLogConfig != null)
                {
                    CoreLog.Configure(null);
                    Destroy(runtimeLogConfig);
                }
            }
        }
    }
}
