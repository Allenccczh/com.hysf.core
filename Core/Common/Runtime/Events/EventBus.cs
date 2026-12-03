using System;
using System.Collections.Generic;

namespace Core.Common.Events
{
    /// <summary>在调用线程按订阅顺序同步分发强类型消息，不提供跨线程并发保证。</summary>
    public sealed class EventBus : IEventBus
    {
        /// <summary>保存事件类型到订阅条目的映射。</summary>
        private readonly Dictionary<Type, List<Subscription>> subscriptions;

        /// <summary>记录事件总线是否已经释放。</summary>
        private bool isDisposed;

        /// <summary>初始化一个没有任何订阅的事件总线。</summary>
        public EventBus()
        {
            subscriptions = new Dictionary<Type, List<Subscription>>();
        }

        /// <inheritdoc/>
        public IDisposable Subscribe<TEvent>(Action<TEvent> handler)
        {
            ThrowIfDisposed();
            if (handler == null)
            {
                throw new ArgumentNullException(nameof(handler));
            }

            Type eventType = typeof(TEvent);
            List<Subscription> eventSubscriptions;
            if (!subscriptions.TryGetValue(eventType, out eventSubscriptions))
            {
                eventSubscriptions = new List<Subscription>();
                subscriptions.Add(eventType, eventSubscriptions);
            }

            Subscription subscription = new Subscription(this, eventType, handler);
            eventSubscriptions.Add(subscription);
            return subscription;
        }

        /// <inheritdoc/>
        public void Publish<TEvent>(TEvent message)
        {
            ThrowIfDisposed();

            List<Subscription> eventSubscriptions;
            if (!subscriptions.TryGetValue(typeof(TEvent), out eventSubscriptions))
            {
                return;
            }

            Action<TEvent>[] handlers = new Action<TEvent>[eventSubscriptions.Count];
            for (int index = 0; index < eventSubscriptions.Count; index++)
            {
                handlers[index] = (Action<TEvent>)eventSubscriptions[index].Handler;
            }

            for (int index = 0; index < handlers.Length; index++)
            {
                handlers[index](message);
            }
        }

        /// <summary>释放事件总线并解除全部订阅；重复调用不会产生副作用。</summary>
        public void Dispose()
        {
            if (isDisposed)
            {
                return;
            }

            isDisposed = true;
            foreach (List<Subscription> eventSubscriptions in subscriptions.Values)
            {
                for (int index = 0; index < eventSubscriptions.Count; index++)
                {
                    eventSubscriptions[index].DetachOwner();
                }
            }

            subscriptions.Clear();
        }

        /// <summary>解除指定订阅，并在对应事件类型没有订阅时移除空集合。</summary>
        /// <param name="subscription">要解除的订阅条目；不允许为 null。</param>
        private void Unsubscribe(Subscription subscription)
        {
            if (isDisposed)
            {
                return;
            }

            List<Subscription> eventSubscriptions;
            if (!subscriptions.TryGetValue(subscription.EventType, out eventSubscriptions))
            {
                return;
            }

            eventSubscriptions.Remove(subscription);
            if (eventSubscriptions.Count == 0)
            {
                subscriptions.Remove(subscription.EventType);
            }
        }

        /// <summary>确认事件总线尚未释放。</summary>
        /// <exception cref="ObjectDisposedException">事件总线已经释放时抛出。</exception>
        private void ThrowIfDisposed()
        {
            if (isDisposed)
            {
                throw new ObjectDisposedException(nameof(EventBus));
            }
        }

        /// <summary>表示一次可独立解除的强类型事件订阅。</summary>
        private sealed class Subscription : IDisposable
        {
            /// <summary>保存当前订阅所属的事件总线；解除后为 null。</summary>
            private EventBus owner;

            /// <summary>初始化一个事件订阅条目。</summary>
            /// <param name="owner">拥有本订阅的事件总线。</param>
            /// <param name="eventType">作为订阅键的事件类型。</param>
            /// <param name="handler">发布时调用的强类型委托。</param>
            public Subscription(EventBus owner, Type eventType, Delegate handler)
            {
                this.owner = owner;
                EventType = eventType;
                Handler = handler;
            }

            /// <summary>获取本订阅对应的事件类型。</summary>
            public Type EventType { get; }

            /// <summary>获取发布时调用的强类型委托。</summary>
            public Delegate Handler { get; }

            /// <summary>解除本次订阅；重复调用不会影响其他订阅。</summary>
            public void Dispose()
            {
                EventBus currentOwner = owner;
                if (currentOwner == null)
                {
                    return;
                }

                owner = null;
                currentOwner.Unsubscribe(this);
            }

            /// <summary>在事件总线整体释放时断开所有者引用，而不再次修改订阅集合。</summary>
            public void DetachOwner()
            {
                owner = null;
            }
        }
    }
}
