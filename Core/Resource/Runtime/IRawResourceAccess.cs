using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Core.Resources
{
    /// <summary>作为 ResourceManager 内部测试替身边界，隔离初始化、Asset 与场景底层操作，不构成并行业务入口。</summary>
    internal interface IRawResourceAccess
    {
        /// <summary>异步初始化底层资源系统；调用方不得用单次等待取消终止共享初始化。</summary>
        /// <returns>底层资源系统完成初始化后的任务。</returns>
        Task InitializeAsync();

        /// <summary>异步加载指定地址和类型的原始资源。</summary>
        /// <typeparam name="T">资源的 Unity 对象类型。</typeparam>
        /// <param name="address">资源地址；不能为空或只包含空白。</param>
        /// <returns>表示原始资源加载结果的任务。</returns>
        Task<T> LoadAsync<T>(string address)
            where T : Object;

        /// <summary>异步加载并激活一个由访问器持有确切句柄的 Single 场景。</summary>
        /// <param name="address">场景地址；不能为空或只包含空白。</param>
        /// <param name="cancellationToken">在场景激活提交前取消底层加载并对称释放句柄的标记。</param>
        /// <param name="preparation">可选的预加载激活门；非空时必须在就绪后等待显式激活。</param>
        /// <returns>成功激活且由访问器持有句柄的场景。</returns>
        Task<Scene> LoadSceneAsync(string address, CancellationToken cancellationToken, ScenePreloadHandle preparation = null);

        /// <summary>释放一次由当前访问器成功加载的原始资源。</summary>
        /// <param name="asset">要释放的资源；不允许为 null。</param>
        void Release(Object asset);

        /// <summary>释放指定场景对应的确切底层句柄；已由 Single 切换或外部卸载的场景只完成句柄清理。</summary>
        /// <param name="scene">要释放的受管理场景。</param>
        void ReleaseScene(Scene scene);
    }

    /// <summary>将 ResourceManager 的初始化、Asset 与场景操作转发到内部静态 ResourceLoader，不承载额外行为。</summary>
    internal sealed class ResourceLoaderAccess : IRawResourceAccess
    {
        /// <inheritdoc/>
        public Task InitializeAsync()
        {
            return ResourceLoader.InitializeAsync();
        }

        /// <inheritdoc/>
        public Task<T> LoadAsync<T>(string address)
            where T : Object
        {
            return ResourceLoader.LoadAsync<T>(address);
        }

        /// <inheritdoc/>
        public Task<Scene> LoadSceneAsync(string address, CancellationToken cancellationToken, ScenePreloadHandle preparation = null)
        {
            return ResourceLoader.LoadSceneAsync(address, cancellationToken, preparation);
        }

        /// <inheritdoc/>
        public void Release(Object asset)
        {
            ResourceLoader.Release(asset);
        }

        /// <inheritdoc/>
        public void ReleaseScene(Scene scene)
        {
            ResourceLoader.ReleaseScene(scene);
        }
    }
}
