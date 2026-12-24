# Silver Pines Trainer

适用于 Windows x64 Steam 版《Silver Pines》的 BepInEx IL2CPP 插件。本项目只包含插件，不包含游戏文件或 BepInEx 加载器。

## 下载和安装

1. 在 [Releases](https://github.com/JoyalLee/silver-pines-trainer/releases) 下载 Windows x64 插件包。
2. 如果游戏尚未安装 BepInEx，先按 [IL2CPP 安装文档](https://docs.bepinex.dev/master/articles/user_guide/installation/unity_il2cpp.html) 安装 Windows x64 版本。测试使用的是 [BepInEx 6.0.0-be.794](https://builds.bepinex.dev/projects/bepinex_be/794/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.794%2B54792c7.zip)。首次启动会生成互操作程序集；生成后退出游戏。
3. 把包里的 `SilverPinesTrainer.dll` 放进游戏目录的 `BepInEx/plugins/SilverPinesTrainer/`。如果已经装过旧版，先备份并替换旧 DLL，不要同时加载两个版本。然后重启游戏。
4. 卸载时退出游戏，移走这个 DLL 即可，不用动游戏文件或其他插件。

## 操作

| 键位 | 功能 |
| --- | --- |
| F6 | 切换实验性第一人称；鼠标转向、W/S 前后、A/D 左右、空格跳跃、Alt 闪避（默认键位） |
| F7 / F8 | 切换镜头距离 / 切换鼠标捕获 |
| F1 | 飞行；WASD 或方向键移动，Q/E 调整景深，Shift 加速。与第一人称步行互斥 |
| F2 | 显示已加载区域的游戏内谜题密码 |
| F3 / F4 / F5 | 切换道具雷达 / 怪物雷达 / 雷达范围 |
| Insert | 显示或隐藏插件界面 |

游戏仍按原版 2.5D 碰撞运行。第一人称的景深移动有范围限制，朝场景背面看可能看到空白。退出第一人称会恢复原按键。

## 编译

先启动一次已安装加载器的游戏，生成 `BepInEx/interop`，然后使用 .NET 6 SDK 或具备 .NET 6 目标包的 SDK：

~~~powershell
dotnet build .\src\SilverPinesTrainer.csproj -c Release "-p:GameRoot=<游戏安装目录>"
~~~

产物位于 `src/bin/Release/net6.0/SilverPinesTrainer.dll`。依赖由本机游戏和 BepInEx 提供，不提交到仓库。

v1.3.0 已验证 DLL 能加载、方向计算和 Unity 键位切换及恢复；未进行完整关卡游玩测试。
