using UnityEngine;

namespace Core.Logging
{
    /// <summary>保存各功能日志分类的启用状态，供统一日志入口在运行时查询。</summary>
    [CreateAssetMenu(
        fileName = "LogConfig",
        menuName = "Core/Logging/Log Config")]
    public sealed class LogConfig : ScriptableObject
    {
        /// <summary>控制关卡编排、输入和界面相关日志是否允许输出。</summary>
        [Tooltip("是否允许 Stage 功能输出 Log、Warning、Error 和异常日志。")]
        [SerializeField] private bool stageEnabled = true;

        /// <summary>控制破坏、爆破和结构模拟相关日志是否允许输出。</summary>
        [Tooltip("是否允许 Destruction 功能输出 Log、Warning、Error 和异常日志。")]
        [SerializeField] private bool destructionEnabled = true;

        /// <summary>控制登录和账号流程相关日志是否允许输出。</summary>
        [Tooltip("是否允许 Login 功能输出 Log、Warning、Error 和异常日志。")]
        [SerializeField] private bool loginEnabled = true;

        /// <summary>控制外部 SDK 接入和回调相关日志是否允许输出。</summary>
        [Tooltip("是否允许 SDK 功能输出 Log、Warning、Error 和异常日志。")]
        [SerializeField] private bool sdkEnabled = true;

        /// <summary>控制资源加载、释放和引用计数日志是否允许输出。</summary>
        [Tooltip("是否允许资源加载、释放和引用计数输出日志；默认关闭以避免高频输出。")]
        [SerializeField] private bool resourceEnabled;

        /// <summary>控制 GameObject 对象池获取、归还和异常日志是否允许输出。</summary>
        [Tooltip("是否允许对象池获取、归还和异常输出日志；默认关闭以避免高频输出。")]
        [SerializeField] private bool poolEnabled;

        /// <summary>控制加载批次和成功进度变化日志是否允许输出。</summary>
        [Tooltip("是否允许加载批次和成功进度变化输出日志；默认关闭以避免诊断日志干扰。")]
        [SerializeField] private bool loadEnabled;

        /// <summary>控制命令开始和终态生命周期日志是否允许输出。</summary>
        [Tooltip("是否允许命令开始、成功、失败和取消生命周期输出日志；默认关闭以避免诊断日志干扰。")]
        [SerializeField] private bool commandEnabled;

        /// <summary>控制 Core UI 打开、关闭、缓存、栈和生命周期日志是否允许输出。</summary>
        [Tooltip("是否允许 Core UI 打开、关闭、缓存、栈和生命周期输出日志。")]
        [SerializeField] private bool uiEnabled = true;

        /// <summary>判断指定功能分类当前是否允许输出日志。</summary>
        /// <param name="category">要查询的功能日志分类；未定义的枚举值视为关闭。</param>
        /// <returns>指定分类已开启时为 true；否则为 false。</returns>
        public bool IsEnabled(LogCategory category)
        {
            switch (category)
            {
                case LogCategory.Stage:
                    return stageEnabled;
                case LogCategory.Destruction:
                    return destructionEnabled;
                case LogCategory.Login:
                    return loginEnabled;
                case LogCategory.Sdk:
                    return sdkEnabled;
                case LogCategory.Resource:
                    return resourceEnabled;
                case LogCategory.Pool:
                    return poolEnabled;
                case LogCategory.Load:
                    return loadEnabled;
                case LogCategory.Command:
                    return commandEnabled;
                case LogCategory.UI:
                    return uiEnabled;
                default:
                    return false;
            }
        }
    }
}
