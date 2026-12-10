namespace Core.Common.Commands
{
    /// <summary>指定新命令相对于同一父级其他命令的调度方式。</summary>
    public enum CommandQueueMode
    {
        /// <summary>加入顺序队列，等待此前顺序命令完成后执行。</summary>
        Sequential,

        /// <summary>加入并发集合，在后续帧与同级其他命令共同推进。</summary>
        Concurrent
    }
}
