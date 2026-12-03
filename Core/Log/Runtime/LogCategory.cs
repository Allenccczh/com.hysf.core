namespace Core.Logging
{
    /// <summary>标识日志所属的功能边界，用于按功能独立控制输出。</summary>
    public enum LogCategory
    {
        /// <summary>关卡编排、输入和界面相关日志。</summary>
        Stage,

        /// <summary>破坏、爆破和结构模拟相关日志。</summary>
        Destruction,

        /// <summary>登录和账号流程相关日志。</summary>
        Login,

        /// <summary>外部 SDK 接入和回调相关日志。</summary>
        Sdk,

        /// <summary>资源加载、释放和引用计数相关日志。</summary>
        Resource,

        /// <summary>GameObject 对象池获取、归还和异常相关日志。</summary>
        Pool,

        /// <summary>加载批次、成功完成权重和界面进度相关日志。</summary>
        Load,

        /// <summary>命令开始、成功、失败和取消生命周期相关日志。</summary>
        Command,

        /// <summary>通用 UI 打开、关闭、缓存、栈和生命周期相关日志。</summary>
        UI
    }
}
