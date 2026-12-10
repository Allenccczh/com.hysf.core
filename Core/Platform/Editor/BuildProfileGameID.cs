using UnityEngine;

namespace Core.Platform.Editor
{
    /// <summary>随团结引擎 Build Profile 保存的马甲 ID。</summary>
    internal sealed class BuildProfileGameID : ScriptableObject
    {
        [SerializeField] internal int gameID;
    }
}
