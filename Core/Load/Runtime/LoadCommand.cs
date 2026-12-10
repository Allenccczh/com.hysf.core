using Core.Common.Commands;

namespace Core.Loading
{
    /// <summary>为启动加载步骤统一登记权重，并在命令成功终态自动累计一次加载进度。</summary>
    public abstract class LoadCommand : Command
    {
        /// <summary>初始化一个具有指定进度权重的加载命令，并立即把权重登记到全局进度记录器。</summary>
        /// <param name="weight">命令成功后贡献的进度权重；必须是大于 0 的有限值。</param>
        /// <exception cref="System.ArgumentOutOfRangeException">权重不是大于 0 的有限值时抛出。</exception>
        /// <exception cref="System.InvalidOperationException">当前加载批次已经开始累计进度时抛出。</exception>
        protected LoadCommand(float weight = 1f)
        {
            LoadProgressTracker.Instance.RegisterWeight(weight);
            Weight = weight;
        }

        /// <summary>取得本命令成功时计入加载进度的正有限权重。</summary>
        public float Weight { get; }

        /// <summary>在命令自身和全部子命令成功后，将本命令权重仅累计一次。</summary>
        protected sealed override void OnSucceeded()
        {
            LoadProgressTracker.Instance.UpdateProgress(Weight);
        }
    }
}
