using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Core.UI.Tests.EditMode
{
    /// <summary>在独立预览场景验证安全区的实际边界、分辨率等比缩放及重复应用，测试对象不保存资源。</summary>
    public sealed class SafeAreaFitterEditModeTests
    {
        /// <summary>本例独占的临时预览场景，结束时关闭。</summary>
        private Scene scene;
        /// <summary>代表全屏画布坐标范围的父矩形，局部原点位于左下角。</summary>
        private RectTransform root;
        /// <summary>被测安全区容器，四角用于验证实际排版边界。</summary>
        private RectTransform container;
        /// <summary>控制安全区锚点和顶部留白的被测组件。</summary>
        private SafeAreaFitter fitter;

        /// <summary>建立720×1280的独立UI坐标范围，不依赖编辑器当前Game视图分辨率。</summary>
        [SetUp]
        public void SetUp()
        {
            scene = EditorSceneManager.NewPreviewScene();
            root = new GameObject("SafeAreaFixture", typeof(RectTransform)).GetComponent<RectTransform>();
            SceneManager.MoveGameObjectToScene(root.gameObject, scene);
            root.pivot = Vector2.zero;
            root.sizeDelta = new Vector2(720f, 1280f);
            container = new GameObject("SafeArea", typeof(RectTransform)).GetComponent<RectTransform>();
            container.SetParent(root, false);
            fitter = container.gameObject.AddComponent<SafeAreaFitter>();
        }

        /// <summary>销毁测试矩形并关闭预览场景，不改变用户场景或Prefab。</summary>
        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(root.gameObject);
            EditorSceneManager.ClosePreviewScene(scene);
        }

        /// <summary>同宽高比的不同像素分辨率产生相同UI边界，顶部在设备安全区内额外保留24个UI单位。</summary>
        /// <param name="width">设备屏幕宽度，单位像素。</param>
        /// <param name="height">设备屏幕高度，单位像素。</param>
        /// <param name="topInset">设备顶部不可用高度，单位像素，与屏幕分辨率等比缩放。</param>
        [TestCase(720, 1280, 80)]
        [TestCase(1080, 1920, 120)]
        public void EquivalentResolutionsKeepTheSameLayout(int width, int height, int topInset)
        {
            fitter.ApplySafeArea(new Rect(0f, 0f, width, height - topInset), new Vector2Int(width, height));
            var corners = new Vector3[4];
            container.GetWorldCorners(corners);
            Assert.That(corners[0].x, Is.EqualTo(0f).Within(0.001f));
            Assert.That(corners[0].y, Is.EqualTo(0f).Within(0.001f));
            Assert.That(corners[2].x, Is.EqualTo(720f).Within(0.001f));
            Assert.That(corners[2].y, Is.EqualTo(1176f).Within(0.001f));
        }

        /// <summary>横屏保留顶部和左右安全区，容器底边延伸至屏幕底部。</summary>
        [Test]
        public void LandscapeInsetsKeepBottomAtScreenEdge()
        {
            root.sizeDelta = new Vector2(1280f, 720f);
            fitter.ApplySafeArea(new Rect(40f, 20f, 1200f, 680f), new Vector2Int(1280, 720));
            var corners = new Vector3[4];
            container.GetWorldCorners(corners);
            Assert.That(corners[0].x, Is.EqualTo(40f).Within(0.001f));
            Assert.That(corners[0].y, Is.EqualTo(0f).Within(0.001f));
            Assert.That(corners[2].x, Is.EqualTo(1240f).Within(0.001f));
            Assert.That(corners[2].y, Is.EqualTo(676f).Within(0.001f));
        }

        /// <summary>反复切换安全区不累计偏移，留白设置为零后可精确恢复全屏边界。</summary>
        [Test]
        public void RepeatedChangesAndZeroPaddingDoNotAccumulate()
        {
            for (int i = 0; i < 3; i++)
            {
                fitter.ApplySafeArea(new Rect(0f, 0f, 720f, 1200f), new Vector2Int(720, 1280));
                fitter.ApplySafeArea(new Rect(0f, 0f, 720f, 1280f), new Vector2Int(720, 1280));
            }
            Assert.That(container.offsetMax.y, Is.EqualTo(-24f));
            var serialized = new SerializedObject(fitter);
            Assert.That(serialized.FindProperty("topPadding").tooltip, Does.Match("[\\u4e00-\\u9fff]"));
            serialized.FindProperty("topPadding").floatValue = 0f;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            fitter.ApplySafeArea(new Rect(0f, 0f, 720f, 1280f), new Vector2Int(720, 1280));
            var corners = new Vector3[4];
            container.GetWorldCorners(corners);
            Assert.That(corners[2].y, Is.EqualTo(1280f).Within(0.001f));
        }

        /// <summary>屏幕尺寸尚未就绪时保留已有布局，不写入无效锚点或丢失顶部留白。</summary>
        [Test]
        public void ZeroScreenSizeKeepsPreviousLayout()
        {
            fitter.ApplySafeArea(new Rect(0f, 0f, 720f, 1200f), new Vector2Int(720, 1280));
            Vector2 min = container.anchorMin;
            Vector2 max = container.anchorMax;
            fitter.ApplySafeArea(Rect.zero, Vector2Int.zero);
            Assert.That(container.anchorMin, Is.EqualTo(min));
            Assert.That(container.anchorMax, Is.EqualTo(max));
            Assert.That(container.offsetMax.y, Is.EqualTo(-24f));
        }
    }
}
