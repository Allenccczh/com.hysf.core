namespace Core.UI
{
    /// <summary>表示一个界面已经完成打开状态提交及打开回调。</summary>
    public readonly struct UIOpenedEvent
    {
        /// <summary>初始化界面打开事件。</summary>
        /// <param name="address">界面的大小写敏感唯一键。</param>
        /// <param name="ui">已打开的界面实例。</param>
        public UIOpenedEvent(string address, UIBase ui)
        {
            Address = address;
            UI = ui;
        }

        /// <summary>获取界面的大小写敏感唯一键。</summary>
        public string Address { get; }

        /// <summary>获取已打开的界面实例。</summary>
        public UIBase UI { get; }
    }

    /// <summary>表示一个界面已经完成关闭状态提交。</summary>
    public readonly struct UIClosedEvent
    {
        /// <summary>初始化界面关闭事件。</summary>
        /// <param name="address">界面的大小写敏感唯一键。</param>
        /// <param name="ui">已关闭的界面实例；外部销毁竞态下可能表现为 Unity 空对象。</param>
        /// <param name="destroyed">是否已从 UIManager 缓存驱逐；资源界面同时请求归还，场景界面仍归场景所有。</param>
        public UIClosedEvent(string address, UIBase ui, bool destroyed)
        {
            Address = address;
            UI = ui;
            Destroyed = destroyed;
        }

        /// <summary>获取界面的大小写敏感唯一键。</summary>
        public string Address { get; }

        /// <summary>获取已关闭的界面实例。</summary>
        public UIBase UI { get; }

        /// <summary>获取本次关闭是否已从 UIManager 缓存驱逐。</summary>
        /// <remarks>资源界面驱逐时会请求归还 ResourceManager；场景界面只会停用且仍归场景所有。</remarks>
        public bool Destroyed { get; }
    }
}
