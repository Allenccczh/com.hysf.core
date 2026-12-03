using System;

namespace Core.Common.Events
{
    /// <summary>定义跨模块同步发布强类型消息及管理订阅生命周期的事件总线。</summary>
    public interface IEventBus : IDisposable
    {
        /// <summary>订阅指定消息类型；返回令牌用于精确解除本次订阅。</summary>
        /// <typeparam name="TEvent">要订阅的消息类型，类型本身作为事件标识。</typeparam>
        /// <param name="handler">收到消息时同步调用的处理器；不允许为 null。</param>
        /// <returns>用于解除本次订阅的令牌；可重复安全释放。</returns>
        IDisposable Subscribe<TEvent>(Action<TEvent> handler);

        /// <summary>在调用线程同步发布一条强类型消息。</summary>
        /// <typeparam name="TEvent">要发布的消息类型，类型本身作为事件标识。</typeparam>
        /// <param name="message">要传递给全部当前订阅者的消息。</param>
        void Publish<TEvent>(TEvent message);
    }
}
