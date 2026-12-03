namespace Core.Common.Commands
{
    /// <summary>描述一个只能调度一次的命令当前所处的执行阶段。</summary>
    public enum CommandState
    {
        /// <summary>命令尚未开始执行。</summary>
        Created,

        /// <summary>命令已经启动，正在等待自身或子命令完成。</summary>
        Running,

        /// <summary>命令及其全部子命令已经成功完成。</summary>
        Succeeded,

        /// <summary>命令自身或任一子命令执行失败。</summary>
        Failed,

        /// <summary>命令在完成前被调度器或父命令取消。</summary>
        Canceled
    }
}
