using System;
using System.Collections.Generic;
using Core.Common.Events;
using NUnit.Framework;

namespace Core.Common.Tests.EditMode
{
    /// <summary>验证强类型事件总线的类型隔离、订阅令牌和同步发布语义。</summary>
    public sealed class EventBusEditModeTests
    {
        /// <summary>验证消息只发送给精确匹配类型的订阅者。</summary>
        [Test]
        public void Publish_DeliversPayloadOnlyToMatchingEventType()
        {
            EventBus eventBus = new EventBus();
            int receivedValue = 0;
            int otherCount = 0;
            eventBus.Subscribe<TestEvent>(message => receivedValue = message.Value);
            eventBus.Subscribe<OtherEvent>(message => otherCount++);

            eventBus.Publish(new TestEvent(17));

            Assert.That(receivedValue, Is.EqualTo(17));
            Assert.That(otherCount, Is.Zero);
            eventBus.Dispose();
        }

        /// <summary>验证订阅令牌只解除对应订阅，并允许重复安全释放。</summary>
        [Test]
        public void SubscriptionToken_DisposesOnlyItsOwnRegistration()
        {
            EventBus eventBus = new EventBus();
            int callCount = 0;
            Action<TestEvent> handler = message => callCount++;
            IDisposable first = eventBus.Subscribe(handler);
            eventBus.Subscribe(handler);

            first.Dispose();
            first.Dispose();
            eventBus.Publish(new TestEvent(1));

            Assert.That(callCount, Is.EqualTo(1));
            eventBus.Dispose();
        }

        /// <summary>验证发布期间的解除和新增订阅从下一次发布开始生效。</summary>
        [Test]
        public void Publish_UsesStableSubscriptionSnapshot()
        {
            EventBus eventBus = new EventBus();
            List<string> trace = new List<string>();
            IDisposable second = null;
            IDisposable third = null;

            eventBus.Subscribe<TestEvent>(
                message =>
                {
                    trace.Add("first");
                    second.Dispose();
                    if (third == null)
                    {
                        third = eventBus.Subscribe<TestEvent>(
                            value => trace.Add("third"));
                    }
                });
            second = eventBus.Subscribe<TestEvent>(message => trace.Add("second"));

            eventBus.Publish(new TestEvent(1));
            eventBus.Publish(new TestEvent(2));

            CollectionAssert.AreEqual(
                new[] { "first", "second", "first", "third" },
                trace);
            eventBus.Dispose();
        }

        /// <summary>验证处理器异常立即传播并阻止后续处理器执行。</summary>
        [Test]
        public void Publish_HandlerFailureStopsRemainingHandlers()
        {
            EventBus eventBus = new EventBus();
            int laterHandlerCalls = 0;
            eventBus.Subscribe<TestEvent>(
                message => throw new InvalidOperationException("event failure"));
            eventBus.Subscribe<TestEvent>(message => laterHandlerCalls++);

            Assert.Throws<InvalidOperationException>(
                () => eventBus.Publish(new TestEvent(1)));
            Assert.That(laterHandlerCalls, Is.Zero);
            eventBus.Dispose();
        }

        /// <summary>验证释放后清空订阅并拒绝新的订阅或发布。</summary>
        [Test]
        public void Dispose_RejectsFurtherUse()
        {
            EventBus eventBus = new EventBus();
            IDisposable subscription = eventBus.Subscribe<TestEvent>(message => { });

            eventBus.Dispose();
            eventBus.Dispose();
            subscription.Dispose();

            Assert.Throws<ObjectDisposedException>(
                () => eventBus.Subscribe<TestEvent>(message => { }));
            Assert.Throws<ObjectDisposedException>(
                () => eventBus.Publish(new TestEvent(1)));
        }

        /// <summary>表示测试使用的主事件载荷。</summary>
        private readonly struct TestEvent
        {
            /// <summary>初始化测试事件载荷。</summary>
            /// <param name="value">用于验证传递结果的整数值。</param>
            public TestEvent(int value)
            {
                Value = value;
            }

            /// <summary>获取测试事件携带的整数值。</summary>
            public int Value { get; }
        }

        /// <summary>表示用于验证类型隔离的另一种事件载荷。</summary>
        private readonly struct OtherEvent
        {
        }
    }
}
