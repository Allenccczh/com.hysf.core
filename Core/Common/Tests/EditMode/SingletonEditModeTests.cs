using System;
using System.Reflection;
using Core.Common.Commands;
using Core.Common.Modules;
using Core.Common.Singletons;
using Core.Loading;
using Core.Resources;
using NUnit.Framework;

namespace Core.Common.Tests.EditMode
{
    /// <summary>验证无反射单例模板的类型隔离、工厂调用与按引用清理合同。</summary>
    public sealed class SingletonEditModeTests
    {
        /// <summary>在每个测试前清理测试单例的静态状态。</summary>
        [SetUp]
        public void SetUp()
        {
            ModuleManager.ResetForTesting();
            FirstTestSingleton.ResetForTesting();
            SecondTestSingleton.ResetForTesting();
        }

        /// <summary>在每个测试后再次清理测试单例，避免失败用例污染后续测试。</summary>
        [TearDown]
        public void TearDown()
        {
            ModuleManager.ResetForTesting();
            FirstTestSingleton.ResetForTesting();
            SecondTestSingleton.ResetForTesting();
        }

        /// <summary>验证同一封闭泛型类型重复访问返回同一实例，且工厂只执行一次。</summary>
        [Test]
        public void Instance_ReusesSameObjectAndInvokesFactoryOnce()
        {
            FirstTestSingleton first = FirstTestSingleton.Instance;
            FirstTestSingleton second = FirstTestSingleton.Instance;

            Assert.That(second, Is.SameAs(first));
            Assert.That(FirstTestSingleton.FactoryCallCount, Is.EqualTo(1));
            Assert.That(FirstTestSingleton.ExistingInstance, Is.SameAs(first));
        }

        /// <summary>验证不同具体单例类型各自保存独立实例槽。</summary>
        [Test]
        public void Instance_IsolatesDifferentClosedTypes()
        {
            FirstTestSingleton first = FirstTestSingleton.Instance;
            SecondTestSingleton second = SecondTestSingleton.Instance;

            Assert.That(first, Is.Not.Null);
            Assert.That(second, Is.Not.Null);
            Assert.That((object)first, Is.Not.SameAs(second));
        }

        /// <summary>验证空工厂与返回空实例的工厂均被明确拒绝，且不会写入实例槽。</summary>
        [Test]
        public void GetOrCreate_RejectsNullFactoryAndNullResult()
        {
            Assert.Throws<ArgumentNullException>(
                () => FirstTestSingleton.GetUsingFactory(null));
            Assert.Throws<ArgumentNullException>(
                () => FirstTestSingleton.GetUsingFactory(() => null));
            Assert.That(FirstTestSingleton.ExistingInstance, Is.Null);
        }

        /// <summary>验证错误对象不能清理实例槽，而正确对象清理后允许工厂创建新实例。</summary>
        [Test]
        public void ClearInstance_RequiresReferenceMatchAndAllowsRecreation()
        {
            FirstTestSingleton original = FirstTestSingleton.Instance;
            FirstTestSingleton detached = FirstTestSingleton.CreateDetached();

            Assert.That(FirstTestSingleton.Clear(detached), Is.False);
            Assert.That(FirstTestSingleton.ExistingInstance, Is.SameAs(original));
            Assert.That(FirstTestSingleton.Clear(original), Is.True);
            Assert.That(FirstTestSingleton.ExistingInstance, Is.Null);

            FirstTestSingleton recreated = FirstTestSingleton.Instance;
            Assert.That(recreated, Is.Not.SameAs(original));
            Assert.That(FirstTestSingleton.FactoryCallCount, Is.EqualTo(2));
        }

        /// <summary>验证当前生产单例服务没有公开实例构造函数。</summary>
        [Test]
        public void ProductionSingletons_HaveNoPublicConstructors()
        {
            Type[] singletonTypes =
            {
                typeof(ModuleManager),
                typeof(CommandScheduler),
                typeof(ResourceManager),
                typeof(LoadProgressTracker)
            };

            foreach (Type singletonType in singletonTypes)
            {
                ConstructorInfo[] constructors = singletonType.GetConstructors(
                    BindingFlags.Instance | BindingFlags.Public);
                Assert.That(
                    constructors,
                    Is.Empty,
                    singletonType.FullName + " must not expose a public constructor.");
            }
        }

        /// <summary>提供第一个可观察工厂次数和实例槽的测试单例。</summary>
        private sealed class FirstTestSingleton : Singleton<FirstTestSingleton>
        {
            /// <summary>记录测试工厂在当前用例中的调用次数。</summary>
            private static int factoryCallCount;

            /// <summary>初始化一个第一个测试单例对象。</summary>
            private FirstTestSingleton()
            {
            }

            /// <summary>取得第一个测试单例。</summary>
            public static FirstTestSingleton Instance => GetOrCreate(Create);

            /// <summary>取得当前测试用例内工厂的调用次数。</summary>
            public static int FactoryCallCount => factoryCallCount;

            /// <summary>查询已有实例且不触发创建。</summary>
            public static FirstTestSingleton ExistingInstance => GetExistingInstance();

            /// <summary>使用指定工厂访问测试实例槽。</summary>
            /// <param name="factory">要传入单例模板的工厂；允许测试传入 <see langword="null"/> 以验证异常。</param>
            /// <returns>工厂创建或实例槽中已有的对象。</returns>
            public static FirstTestSingleton GetUsingFactory(Func<FirstTestSingleton> factory)
            {
                return GetOrCreate(factory);
            }

            /// <summary>创建一个不写入实例槽的独立对象，用于验证引用匹配清理。</summary>
            /// <returns>与实例槽无关的测试对象。</returns>
            public static FirstTestSingleton CreateDetached()
            {
                return new FirstTestSingleton();
            }

            /// <summary>尝试按预期对象引用清理测试实例槽。</summary>
            /// <param name="expectedInstance">预期当前实例槽持有的对象。</param>
            /// <returns>引用匹配且成功清理时为 <see langword="true"/>。</returns>
            public static bool Clear(FirstTestSingleton expectedInstance)
            {
                return ClearInstance(expectedInstance);
            }

            /// <summary>清理测试静态状态并把工厂计数恢复为零。</summary>
            public static void ResetForTesting()
            {
                FirstTestSingleton existingInstance = GetExistingInstance();
                if (existingInstance != null)
                {
                    ClearInstance(existingInstance);
                }

                factoryCallCount = 0;
            }

            /// <summary>创建并统计一个第一个测试单例。</summary>
            /// <returns>新创建的测试单例。</returns>
            private static FirstTestSingleton Create()
            {
                factoryCallCount++;
                return new FirstTestSingleton();
            }
        }

        /// <summary>提供用于验证封闭泛型静态状态隔离的第二个测试单例。</summary>
        private sealed class SecondTestSingleton : Singleton<SecondTestSingleton>
        {
            /// <summary>初始化一个第二个测试单例对象。</summary>
            private SecondTestSingleton()
            {
            }

            /// <summary>取得第二个测试单例。</summary>
            public static SecondTestSingleton Instance =>
                GetOrCreate(() => new SecondTestSingleton());

            /// <summary>清理第二个测试单例的静态状态。</summary>
            public static void ResetForTesting()
            {
                SecondTestSingleton existingInstance = GetExistingInstance();
                if (existingInstance != null)
                {
                    ClearInstance(existingInstance);
                }
            }
        }
    }
}
