namespace Core.Common.Modules
{
    /// <summary>
    /// 定义由模块管理器统一启动、逐帧驱动和停止的长期运行功能；生产实现必须通过
    /// <see cref="Module{TSelf}"/> 获得单例和自动登记能力，测试替身可直接实现本接口。
    /// </summary>
    public interface IModule
    {
        /// <summary>启动模块并建立其运行期状态；重复启动由模块管理器负责阻止。</summary>
        void Start();

        /// <summary>驱动模块执行一次帧更新。</summary>
        /// <param name="deltaTime">自上一帧起经过的秒数，通常来自 Unity 的 Time.deltaTime。</param>
        void Tick(float deltaTime);

        /// <summary>停止模块并释放本次运行期状态；调用顺序与启动顺序相反。</summary>
        void Stop();
    }
}
