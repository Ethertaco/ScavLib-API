<h1 align="center">ScavLib API</h1>

<p align="center">《Casualties: Unknown》的 Mod 开发框架</p>
<p align="center"><sub>我们没有 Logo :(</sub></p>

<p align="center">
  <img alt="ScavLib API 0.11.0.0" src="https://img.shields.io/badge/ScavLib%20API-0.11.0.0-3688C7?style=flat-square&amp;labelColor=253347">
  <img alt="Casualties Unknown 1.0.2" src="https://img.shields.io/badge/Casualties%20Unknown-1.0.2-427B68?style=flat-square&amp;labelColor=253347">
  <a href="LICENSE"><img alt="许可证 MIT" src="https://img.shields.io/badge/%E8%AE%B8%E5%8F%AF%E8%AF%81-MIT-8A6D3A?style=flat-square&amp;labelColor=253347"></a>
</p>

<p align="center">
  <a href="#install">安装</a> | <a href="#build">从源码构建</a> | <a href="#mod-development">开发 Mod</a> | <a href="https://www.nexusmods.com/scavprototype/mods/83">Nexus Mods</a> | <a href="https://wiki.ethertaco.org/zh/scavlib/">中文 Wiki</a> | <a href="README.md">English</a>
</p>

<a name="install"></a>

## 安装

1. 安装 BepInEx 5（Unity Mono）并启动一次游戏。

2. 将 ScavLib API （最好带上它的拓展） 和你要玩的 Mod 所需模块放入 `BepInEx/plugins/` 下的 ScavLibAPI 文件夹（便于整理）。

3. 我们推荐各模块与核心使用同一次构建的版本以免出错。

| DLL | 用途 |
| --- | --- |
| `ScavLib API.dll` | 核心框架 |
| `ScavLib API.UI.dll` | 界面、浮层、JSON UI 和迷你游戏 |
| `ScavLib API.Traps.dll` | 可复用的陷阱配置和效果 |
| `ScavLib API.Shader.dll` | 屏幕着色器与渲染效果 |
| `ScavLib API.Audio.dll` | MP3 和 Ogg Vorbis 导入 |

您可以在启动后在 `BepInEx/LogOutput.log` 查看 `[ScavLib]` 的加载记录来确认ScavLib API是否正常安装，您也可以在游戏内控制台中使用scavlib status进行确认。

<a name="compatibility"></a>

### 联机兼容

SLA 可独立安装，也可与 CUCoreLib（CCL）（`1.1.x` 至 `1.2.x`
） 同时安装。纯 CCL 客端也可以加入同时安装了 SLA+CCL 主机的房间

*CCL是一个由jimmyking开发的一个Mod前置库，您可以点击[这里](https://github.com/jimmyking9999999/CUCoreLib)查看CCL的源码库*

<a name="build"></a>

## 从源码构建

准备 .NET SDK、.NET Framework 4.8 Developer Pack 和装好 BepInEx 5 的游戏正式版 `1.0.2`。从仓库根目录打开 PowerShell，把第一行改为你的游戏路径。

```powershell
$gamePath = 'C:\Path\To\Casualties Unknown 1.0.2'
dotnet build '.\ScavLib API.sln' -c Release "-p:GamePath=$gamePath"
```

MSBuild 从 `CasualtiesUnknown_Data/Managed` 和 `BepInEx/core` 读取游戏依赖，并将 Release DLL 写入 `bin/Release/`。

<a name="mod-development"></a>

## 开发 Mod

在 Mod 项目里引用 `ScavLib API.dll`，目标框架用 `net48`，并声明 `[BepInDependency("com.kanisuko.scavlib")]`。直接使用选装模块的类型时，也需要引用对应的 DLL。

把写好的物品、液体和配方 Builder 放进同一个批次。

```csharp
ContentBatch.Create()
    .Add(recipe)
    .Add(bottle)
    .Add(drink)
    .Submit();
```

SLA 会等待游戏表就绪，按依赖顺序登记。即使配方先提交，也能引用同批的瓶子和饮料。登记出错时，日志会写明原因。

已有 C# 使用回调的 Mod，可以选用效果编译器，把 `[CompileUseEffect]` 支持的回调生成可下发的效果规则。 [效果编译器源码](tools/ScavLib.EffectCompiler/ScavLib.EffectCompiler.csproj)

## 特别说明

本项目**使用了 AI 辅助开发**进行代码辅助编写，文档整理之类的内容。

本人仍然参与了基础代码编写，代码和文档审查，测试之类的内容，关键任务仍然由人类把控。

[Casualties Unknown - Orsoniks](https://store.steampowered.com/app/4576490/Casualties_Unknown/)

[CUCoreLib - JimmyKing](https://github.com/jimmyking9999999/CUCoreLib/)

[Creature - Casualties Together](https://github.com/creaturefeaturelarry/casualties-together)

## 关于贡献

请查看[CONTRIBUTING](CONTRIBUTING.zh.md)来了解

## 许可证

ScavLib API 采用 MIT 许可证分发。 [LICENSE](LICENSE)
