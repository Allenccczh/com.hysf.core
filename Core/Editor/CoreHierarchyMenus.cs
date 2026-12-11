using Core.Audio;
using Core.Fps;
using Core.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Core.Editor
{
    /// <summary>通过 Hierarchy 菜单创建可直接使用的 Core 场景对象。</summary>
    internal static class CoreHierarchyMenus
    {
        [MenuItem("GameObject/Hysf Core/UI Root", false, 10)]
        private static void CreateUIRoot(MenuCommand command)
        {
            var root = new GameObject("UIRoot", typeof(RectTransform), typeof(Canvas),
                typeof(CanvasScaler), typeof(GraphicRaycaster));
            root.layer = LayerMask.NameToLayer("UI");
            root.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            CanvasScaler scaler = root.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080f, 1920f);
            scaler.matchWidthOrHeight = 0.5f;

            var panels = new GameObject("Panels", typeof(RectTransform), typeof(UIManager));
            GameObjectUtility.SetParentAndAlign(panels, root);
            var rect = (RectTransform)panels.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            RegisterRoot(root, command);
            if (Object.FindObjectOfType<EventSystem>() == null)
            {
                var eventSystem = new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
                Undo.RegisterCreatedObjectUndo(eventSystem, "Create EventSystem");
            }
        }

        [MenuItem("GameObject/Hysf Core/Audio Resident (2D Only)", false, 20)]
        private static void CreateAudio2D(MenuCommand command) => CreateAudioResident(command, 0);

        [MenuItem("GameObject/Hysf Core/Audio Resident (2D + 3D)", false, 21)]
        private static void CreateAudio3D(MenuCommand command) => CreateAudioResident(command, 16);

        [MenuItem("GameObject/Hysf Core/FPS HUD", false, 30)]
        private static void CreateFpsHud(MenuCommand command)
        {
            RegisterRoot(new GameObject("FpsHud", typeof(FpsHud)), command);
        }

        private static void CreateAudioResident(MenuCommand command, int poolSize)
        {
            var root = new GameObject("AudioResident", typeof(AudioManager));
            var manager = new SerializedObject(root.GetComponent<AudioManager>());
            manager.FindProperty("sound3DPoolSize").intValue = poolSize;
            manager.FindProperty("autoCreateMissingComponents").boolValue = true;
            manager.FindProperty("manageAudioListener").boolValue = true;
            manager.ApplyModifiedPropertiesWithoutUndo();
            RegisterRoot(root, command);
        }

        private static void RegisterRoot(GameObject root, MenuCommand command)
        {
            GameObjectUtility.SetParentAndAlign(root, command.context as GameObject);
            Undo.RegisterCreatedObjectUndo(root, "Create " + root.name);
            Selection.activeObject = root;
        }
    }
}
