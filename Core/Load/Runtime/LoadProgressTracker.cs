using System;
using System.Globalization;
using Core.Common.Singletons;
using Core.Logging;
using UnityEngine;

namespace Core.Loading
{
    /// <summary>记录启动加载命令的总权重与成功完成权重，不参与命令调度或 UI 刷新。</summary>
    public sealed class LoadProgressTracker : Singleton<LoadProgressTracker>
    {
        /// <summary>用于吸收不同完成顺序产生的双精度末尾舍入误差。</summary>
        private const double CompletionTolerance = 0.000001d;

        /// <summary>保存当前加载批次已经登记的总权重。</summary>
        private double totalWeight;

        /// <summary>保存当前加载批次已经成功完成的累计权重。</summary>
        private double completedWeight;

        /// <summary>标记当前批次是否已经完成过命令；封存后不得继续登记新权重。</summary>
        private bool isRegistrationSealed;

        /// <summary>初始化一个零进度且尚未封存登记的加载进度记录器。</summary>
        private LoadProgressTracker()
        {
        }

        /// <summary>取得当前运行会话惰性创建的唯一加载进度记录器。</summary>
        public static LoadProgressTracker Instance =>
            GetOrCreate(() => new LoadProgressTracker());

        /// <summary>取得归一化成功进度；没有登记权重时为 0，返回值始终位于 0 至 1。</summary>
        public float Progress
        {
            get
            {
                if (totalWeight <= 0d || completedWeight <= 0d)
                {
                    return 0f;
                }

                if (completedWeight >= totalWeight)
                {
                    return 1f;
                }

                return (float)(completedWeight / totalWeight);
            }
        }

        /// <summary>清空当前加载批次的权重和进度，并允许登记下一批命令。</summary>
        public void Reset()
        {
            totalWeight = 0d;
            completedWeight = 0d;
            isRegistrationSealed = false;
        }

        /// <summary>在命令执行前登记一个正有限权重；首次成功累计后不再允许登记。</summary>
        /// <param name="weight">命令对总进度的权重；必须是大于 0 的有限值。</param>
        /// <exception cref="ArgumentOutOfRangeException">权重不是大于 0 的有限值时抛出。</exception>
        /// <exception cref="InvalidOperationException">当前批次已经成功完成过命令时抛出。</exception>
        internal void RegisterWeight(float weight)
        {
            ValidateWeight(weight);
            if (isRegistrationSealed)
            {
                throw new InvalidOperationException(
                    "Load command weights cannot be registered after progress has started.");
            }

            totalWeight += weight;
        }

        /// <summary>累计一个已经成功完成的正有限权重，在首次成功后封存登记集合，并按配置报告最新进度。</summary>
        /// <param name="weight">已经成功完成的命令权重；必须已包含在尚未完成的登记权重内。</param>
        /// <exception cref="ArgumentOutOfRangeException">权重不是大于 0 的有限值时抛出。</exception>
        /// <exception cref="InvalidOperationException">没有足够的已登记剩余权重可供累计时抛出。</exception>
        internal void UpdateProgress(float weight)
        {
            ValidateWeight(weight);
            double updatedWeight = completedWeight + weight;
            double allowedTolerance = Math.Max(
                CompletionTolerance,
                Math.Abs(totalWeight) * CompletionTolerance);
            if (updatedWeight - totalWeight > allowedTolerance)
            {
                throw new InvalidOperationException(
                    "Completed load weight cannot exceed the registered total weight.");
            }

            isRegistrationSealed = true;
            completedWeight = updatedWeight;
            if (Math.Abs(totalWeight - completedWeight) <= allowedTolerance)
            {
                completedWeight = totalWeight;
            }

            if (CoreLog.IsEnabled(LogCategory.Load))
            {
                CoreLog.Log(
                    LogCategory.Load,
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "[Load] ProgressAdvanced deltaWeight={0:0.###} " +
                        "completedWeight={1:0.###} totalWeight={2:0.###} progress={3:0.#}%.",
                        weight,
                        completedWeight,
                        totalWeight,
                        Progress * 100f));
            }
        }

        /// <summary>验证一个权重是大于 0 的有限单精度数值。</summary>
        /// <param name="weight">要验证的命令权重。</param>
        /// <exception cref="ArgumentOutOfRangeException">权重不是大于 0 的有限值时抛出。</exception>
        private static void ValidateWeight(float weight)
        {
            if (weight <= 0f || float.IsNaN(weight) || float.IsInfinity(weight))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(weight),
                    weight,
                    "Load command weight must be finite and greater than zero.");
            }
        }

        /// <summary>在 Unity 子系统初始化时清理已有记录器实例，且不会因为重置而创建新实例。</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetSessionState()
        {
            LoadProgressTracker previousInstance = GetExistingInstance();
            if (previousInstance == null)
            {
                return;
            }

            previousInstance.Reset();
            ClearInstance(previousInstance);
        }
    }
}
