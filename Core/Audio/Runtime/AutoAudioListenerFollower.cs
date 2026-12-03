using UnityEngine;
using UnityEngine.SceneManagement;

namespace Core.Audio
{
    /// <summary>让常驻 AudioListener 在活动场景间跟随当前启用的 MainCamera，不持有场景相机的长期序列化引用。</summary>
    [DefaultExecutionOrder(10000)]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(AudioListener))]
    public sealed class AutoAudioListenerFollower : MonoBehaviour
    {
        /// <summary>当前用于同步监听器姿态的 MainCamera；相机失效或活动场景变化时清空并重新解析。</summary>
        private Camera targetCamera;

        /// <summary>启用时订阅活动场景变化并尝试取得当前 MainCamera；没有相机时保持监听器现有姿态。</summary>
        private void OnEnable()
        {
            SceneManager.activeSceneChanged += HandleActiveSceneChanged;
            targetCamera = null;
            TryResolveTargetCamera();
        }

        /// <summary>每帧末尾在相机表现更新之后同步监听器世界坐标和旋转；仅在缓存失效时重新查找相机。</summary>
        private void LateUpdate()
        {
            if (!IsUsableTarget(targetCamera))
            {
                targetCamera = null;
                TryResolveTargetCamera();
            }

            if (targetCamera != null)
            {
                transform.SetPositionAndRotation(
                    targetCamera.transform.position,
                    targetCamera.transform.rotation);
            }
        }

        /// <summary>停用时解除场景事件并释放场景相机引用，避免常驻监听器保留已卸载对象。</summary>
        private void OnDisable()
        {
            SceneManager.activeSceneChanged -= HandleActiveSceneChanged;
            targetCamera = null;
        }

        /// <summary>活动场景变化时使旧相机缓存失效，新场景相机由后续 LateUpdate 解析。</summary>
        /// <param name="previousScene">刚失去活动状态的场景；可能已经开始卸载。</param>
        /// <param name="newScene">新的活动场景；允许暂时尚未包含启用的 MainCamera。</param>
        private void HandleActiveSceneChanged(Scene previousScene, Scene newScene)
        {
            targetCamera = null;
        }

        /// <summary>从当前场景状态解析启用且带 MainCamera Tag 的相机。</summary>
        private void TryResolveTargetCamera()
        {
            Camera candidate = Camera.main;
            targetCamera = IsUsableTarget(candidate) ? candidate : null;
        }

        /// <summary>检查相机是否仍可作为空间音频监听目标。</summary>
        /// <param name="candidate">待检查的相机；允许为 <see langword="null"/>。</param>
        /// <returns>相机存在、已启用、层级激活且仍带 MainCamera Tag 时返回 <see langword="true"/>。</returns>
        private static bool IsUsableTarget(Camera candidate)
        {
            return candidate != null &&
                candidate.isActiveAndEnabled &&
                candidate.gameObject.CompareTag("MainCamera");
        }
    }
}
