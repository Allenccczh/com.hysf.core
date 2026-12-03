# Hysf Core

Hysf Core 是面向 Unity 小游戏的基础运行库，以 Unity Package Manager（UPM）包 `com.hysf.core` 发布。它提供事件总线、命令调度、本地存储和存档，以及基于 Addressables 的资源与场景加载、加载进度、对象池、音频播放、UI 管理、日志和帧率显示。

## 适用版本

- 包清单声明的最低 Unity 版本为 **2022.3**。
- `v0.1.0` 已在**团结引擎 1.10.1**（编辑器版本 `2022.3.62t13`）完成编译和测试。

## 通过 Git URL 安装

1. 确认本机已安装 Git，并能在命令行运行 `git --version`。
2. 在 Unity 编辑器中打开 **Window → Package Manager**，点击左上角 **+**，选择 **Add package from git URL...**。
3. 粘贴下方地址，点击 **Add**。末尾的 `#v0.1.0` 将项目固定在该发布版本。

```text
https://github.com/Allenccczh/com.hysf.core.git#v0.1.0
```

安装完成后，可在 Package Manager 的 **In Project** 列表中找到 **Hysf Core**。UPM 会自动解析包清单中声明的 Addressables、uGUI 等依赖。

如果已经把仓库克隆到本机，也可以选择 **+ → Add package from disk...**，选中仓库根目录的 `package.json`。

## 在业务脚本中使用

如果业务脚本使用自定义程序集定义（`.asmdef`），在其 **Assembly Definition References** 中添加 `Core.Runtime`。默认的 `Assembly-CSharp` 可以直接引用包中的类型。

例如，使用 `LocalStorage` 记录玩家最近解锁的关卡。首次读取时，`GetInt` 返回 `null`，示例以第 1 关作为默认值。

```csharp
using Core.Common.Storage;

public static class LevelProgress
{
    private const string LevelKey = "progress.unlockedLevel";

    public static int Load() => LocalStorage.GetInt(LevelKey) ?? 1;

    public static void Save(int level) => LocalStorage.SetInt(LevelKey, level);
}
```

使用资源或场景加载模块时，需要在游戏项目中创建 Addressables Settings，并为要加载的资源或场景分配地址。
