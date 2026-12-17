namespace Core.Logging
{
    /// <summary>标识日志所属的功能边界，用于按功能独立控制输出。</summary>
    public enum LogCategory
    {
        /// <summary>关卡编排、输入和界面相关日志。</summary>
        Stage = 0,

        /// <summary>登录和账号流程相关日志。</summary>
        Login = 2,

        /// <summary>外部 SDK 接入和回调相关日志。</summary>
        Sdk = 3,

        /// <summary>资源加载、释放和引用计数相关日志。</summary>
        Resource = 4,

        /// <summary>GameObject 对象池获取、归还和异常相关日志。</summary>
        Pool = 5,

        /// <summary>加载批次、成功完成权重和界面进度相关日志。</summary>
        Load = 6,

        /// <summary>命令开始、成功、失败和取消生命周期相关日志。</summary>
        Command = 7,

        /// <summary>通用 UI 打开、关闭、缓存、栈和生命周期相关日志。</summary>
        UI = 8,

        /// <summary>Core 平台初始化、登录和广告相关日志。</summary>
        Platform = 9,

        /// <summary>音乐、音效和音频组件相关日志。</summary>
        Audio = 10,

        /// <summary>网络请求、重试与短连接日志。</summary>
        Net = 11,

        /// <summary>远程配置下载与解析。</summary>
        Config = 12,

        /// <summary>本地记录和业务日志上报。</summary>
        Record = 13,

        /// <summary>云存档解析、合并与同步。</summary>
        Save = 14
    }
}
