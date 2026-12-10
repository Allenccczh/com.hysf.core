using UnityEngine;
using DeviceScreen = UnityEngine.Device.Screen;

namespace Core.UI
{
    /// <summary>为全屏的屏幕空间 UI 保留顶部和左右安全区，并让容器底边贴到屏幕底部。</summary>
    [DisallowMultipleComponent, RequireComponent(typeof(RectTransform)), DefaultExecutionOrder(-300)]
    public sealed class SafeAreaFitter : MonoBehaviour
    {
        /// <summary>安全区顶部额外预留的画布局部单位，不随设备像素密度直接变化；有效值非负。</summary>
        [SerializeField, Min(0f), Tooltip("安全区顶部额外留白，单位为画布UI坐标，随CanvasScaler整体缩放；必须非负，0表示仅避开设备遮挡。")]
        private float topPadding = 24f;
        /// <summary>本组件控制的容器矩形，不修改父节点或子节点布局参数。</summary>
        private RectTransform target;
        /// <summary>上次成功应用的设备安全矩形，单位为屏幕像素。</summary>
        private Rect lastSafeArea;
        /// <summary>上次成功应用的屏幕宽高，单位为像素。</summary>
        private Vector2Int lastScreenSize;
        /// <summary>上次成功应用的顶部留白，用于响应运行期间的Inspector调整。</summary>
        private float lastTopPadding;

        /// <summary>启用时缓存容器并立即适配，重复启用始终从设备安全区重新计算。</summary>
        private void OnEnable()
        {
            target = (RectTransform)transform;
            ApplySafeArea(DeviceScreen.safeArea, new Vector2Int(DeviceScreen.width, DeviceScreen.height));
        }

        /// <summary>仅在安全区、屏幕尺寸或顶部留白变化时更新容器，支持旋转设备和模拟器尺寸切换。</summary>
        private void Update()
        {
            Rect safeArea = DeviceScreen.safeArea;
            Vector2Int size = new Vector2Int(DeviceScreen.width, DeviceScreen.height);
            if (safeArea != lastSafeArea || size != lastScreenSize || topPadding != lastTopPadding)
                ApplySafeArea(safeArea, size);
        }

        /// <summary>按设备安全区设置顶部和左右锚点，底部锚点贴屏。顶部留白使用 UI 局部单位，视口尺寸无效时保留布局。</summary>
        /// <param name="safeArea">以屏幕左下角为原点的有效安全矩形，单位像素，由设备或模拟器提供。</param>
        /// <param name="screenSize">安全区所属的屏幕宽高，单位像素；任一分量非正时暂不更新。</param>
        internal void ApplySafeArea(Rect safeArea, Vector2Int screenSize)
        {
            if (screenSize.x <= 0 || screenSize.y <= 0) return;
            if (target == null) target = (RectTransform)transform;
            target.anchorMin = new Vector2(safeArea.xMin / screenSize.x, 0f);
            target.anchorMax = new Vector2(safeArea.xMax / screenSize.x, safeArea.yMax / screenSize.y);
            target.offsetMin = Vector2.zero;
            target.offsetMax = new Vector2(0f, -Mathf.Max(0f, topPadding));
            lastSafeArea = safeArea;
            lastScreenSize = screenSize;
            lastTopPadding = topPadding;
        }
    }
}
