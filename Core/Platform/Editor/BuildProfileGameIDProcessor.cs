using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Core.Logging;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Core.Platform.Editor
{
    /// <summary>扩展小游戏 Build Profile，在播放器打包前写入所选马甲 ID。</summary>
    internal sealed class BuildProfileGameIDProcessor : BuildPlayerProcessor, IPostprocessBuildWithReport
    {
        private const string TEMP_ROOT = "Assets/HysfCoreBuildTemp";
        private const string RESOURCE_PATH = TEMP_ROOT + "/Resources/" + AppConfig.BUILD_GAME_ID_RESOURCE + ".txt";
        private const string TEMP_MARKER = "Library/HysfCoreBuildGameID.pending";

        private static readonly Assembly s_editor = typeof(UnityEditor.Editor).Assembly;
        private static readonly Type s_profileType = s_editor.GetType("UnityEditor.Build.Profile.BuildProfile");
        private static readonly Type s_subtargetType = s_editor.GetType("UnityEditor.MiniGameBuildSubtarget");
        private static readonly PropertyInfo s_subtarget = s_profileType?.GetProperty("subtarget");
        private static readonly PropertyInfo s_buildProfiles = typeof(EditorBuildSettings).GetProperty("buildProfiles");
        private static readonly Type s_profileEntryType = s_buildProfiles?.PropertyType.GetElementType();
        private static readonly PropertyInfo s_enabled = s_profileEntryType?.GetProperty("enabled");
        private static readonly MethodInfo s_getBuildProfile = s_profileEntryType?.GetMethod("GetBuildProfile", Type.EmptyTypes);

        public override int callbackOrder => 0;

        [InitializeOnLoadMethod]
        private static void initialize()
        {
            if (s_enabled != null && s_getBuildProfile != null && s_subtargetType != null && s_subtarget != null)
                UnityEditor.Editor.finishedDefaultHeaderGUI += drawGameID;

            EditorApplication.quitting += removeGeneratedResource;
            if (File.Exists(TEMP_MARKER)) EditorApplication.update += cleanupWhenIdle;
        }

        private static bool isMiniGameProfile(UnityEngine.Object profile)
        {
            if (profile == null || !s_profileType.IsInstanceOfType(profile)) return false;
            string subtarget = Enum.GetName(s_subtargetType, s_subtarget.GetValue(profile));
            return subtarget == "WeChat" || subtarget == "DouYin";
        }

        private static BuildProfileGameID getBinding(UnityEngine.Object profile) =>
            AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(profile)).OfType<BuildProfileGameID>().FirstOrDefault();

        private static void drawGameID(UnityEditor.Editor editor)
        {
            if (editor.targets.Length != 1 || !isMiniGameProfile(editor.target)) return;
            string path = AssetDatabase.GetAssetPath(editor.target);
            if (string.IsNullOrEmpty(path)) return;

            BuildProfileGameID binding = getBinding(editor.target);
            EditorGUI.BeginChangeCheck();
            int gameID = EditorGUILayout.DelayedIntField(
                new GUIContent("Game ID", "对应 AppConfig 注册的 gameID。填 0 时沿用原构建流程。"),
                binding == null ? 0 : binding.gameID);
            if (!EditorGUI.EndChangeCheck()) return;
            if (gameID < 0)
            {
                CoreLog.Warning(LogCategory.Platform, "[Core.Platform] Game ID 必须为正整数，或填 0 清除绑定。");
                return;
            }

            if (binding == null)
            {
                binding = ScriptableObject.CreateInstance<BuildProfileGameID>();
                binding.name = "Hysf Core Game ID";
                binding.hideFlags = HideFlags.HideInHierarchy;
                AssetDatabase.AddObjectToAsset(binding, editor.target);
                Undo.RegisterCreatedObjectUndo(binding, "绑定马甲 Game ID");
            }
            else
            {
                Undo.RecordObject(binding, "修改马甲 Game ID");
            }

            binding.gameID = gameID;
            EditorUtility.SetDirty(binding);
            AssetDatabase.SaveAssetIfDirty(editor.target);
        }

        public override void PrepareForBuild(BuildPlayerContext context)
        {
            removeGeneratedResource();
            if (s_enabled == null || s_getBuildProfile == null || s_subtargetType == null || s_subtarget == null ||
                !Enum.TryParse("MiniGame", out BuildTarget miniGame) || context.BuildPlayerOptions.target != miniGame)
                return;

            // 团结 2022.3.62t13 的播放器构建回调通过勾选状态识别 Profile。
            var bindings = ((Array)s_buildProfiles.GetValue(null)).Cast<object>()
                .Where(entry => (bool)s_enabled.GetValue(entry))
                .Select(entry => (UnityEngine.Object)s_getBuildProfile.Invoke(entry, null))
                .Where(isMiniGameProfile)
                .Select(getBinding)
                .ToArray();
            BuildProfileGameID binding = bindings.FirstOrDefault(item => item != null && item.gameID > 0);
            if (binding == null) return;
            if (bindings.Length != 1)
                throw new BuildFailedException("配置了 Game ID 时，请在 Build Settings 中只勾选本次要构建的一个小游戏 Build Profile。");
            if ((context.BuildPlayerOptions.options & BuildOptions.BuildScriptsOnly) != 0)
                throw new BuildFailedException("Game ID 需要随游戏数据导出，请使用普通 Build。");
            if (Directory.Exists(TEMP_ROOT))
                throw new BuildFailedException($"无法写入构建 Game ID，临时目录已存在。{TEMP_ROOT}");

            File.WriteAllText(TEMP_MARKER, string.Empty);
            EditorApplication.update -= cleanupWhenIdle;
            EditorApplication.update += cleanupWhenIdle;
            try
            {
                string folder = Path.GetDirectoryName(RESOURCE_PATH).Replace('\\', '/');
                Directory.CreateDirectory(folder);
                File.WriteAllText(RESOURCE_PATH, binding.gameID.ToString(CultureInfo.InvariantCulture));
                AssetDatabase.ImportAsset(TEMP_ROOT, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ImportRecursive);
                if (AssetDatabase.LoadAssetAtPath<TextAsset>(RESOURCE_PATH) == null)
                    throw new BuildFailedException("未能导入构建 Game ID 资源。");

                CoreLog.Log(LogCategory.Platform, $"[Core.Platform] 本次构建选用 gameID {binding.gameID}。");
            }
            catch
            {
                removeGeneratedResource();
                throw;
            }
        }

        public void OnPostprocessBuild(BuildReport report) => removeGeneratedResource();

        /// <summary>处理取消和构建失败时未调用后处理的情况。</summary>
        private static void cleanupWhenIdle()
        {
            if (BuildPipeline.isBuildingPlayer) return;
            EditorApplication.update -= cleanupWhenIdle;
            removeGeneratedResource();
        }

        private static void removeGeneratedResource()
        {
            if (!File.Exists(TEMP_MARKER)) return;
            if (File.Exists(RESOURCE_PATH) && !AssetDatabase.DeleteAsset(RESOURCE_PATH)) File.Delete(RESOURCE_PATH);

            string folder = Path.GetDirectoryName(RESOURCE_PATH).Replace('\\', '/');
            while (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                if (!AssetDatabase.DeleteAsset(folder)) Directory.Delete(folder);
                if (folder == TEMP_ROOT) break;
                folder = Path.GetDirectoryName(folder).Replace('\\', '/');
            }

            File.Delete(TEMP_MARKER);
        }
    }
}
