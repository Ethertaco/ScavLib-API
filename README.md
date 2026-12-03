<h1 align="center">ScavLib API</h1>

<p align="center">A modding framework for Casualties: Unknown</p>
<p align="center"><sub>We don’t have a logo :(</sub></p>

<p align="center">
  <img alt="ScavLib API 0.11.0.0" src="https://img.shields.io/badge/ScavLib%20API-0.11.0.0-3688C7?style=flat-square&amp;labelColor=253347">
  <img alt="Casualties Unknown 1.0.2" src="https://img.shields.io/badge/Casualties%20Unknown-1.0.2-427B68?style=flat-square&amp;labelColor=253347">
  <a href="LICENSE"><img alt="MIT license" src="https://img.shields.io/badge/License-MIT-8A6D3A?style=flat-square&amp;labelColor=253347"></a>
</p>

<p align="center">
  <a href="#install">Install</a> | <a href="#build">Build from source</a> | <a href="#mod-development">Mod development</a> | <a href="https://www.nexusmods.com/scavprototype/mods/83">Nexus Mods</a> | <a href="https://wiki.ethertaco.org/scavlib/">Wiki</a> | <a href="README.zh.md">简体中文</a>
</p>

<a name="install"></a>

## Install

1. Install BepInEx 5 (Unity Mono) and launch the game once.

2. Place ScavLib API, preferably with its extensions, and the modules your mods require in a `ScavLibAPI` folder under `BepInEx/plugins/` to keep everything together.

3. We recommend using the core and modules from the same build to avoid compatibility issues.

| DLL | Purpose |
| --- | --- |
| `ScavLib API.dll` | Core framework |
| `ScavLib API.UI.dll` | Interfaces, overlays, JSON UI, and minigames |
| `ScavLib API.Traps.dll` | Reusable trap configurations and effects |
| `ScavLib API.Shader.dll` | Screen shaders and rendering effects |
| `ScavLib API.Audio.dll` | MP3 and Ogg Vorbis imports |

After launching the game, check the `[ScavLib]` entries in `BepInEx/LogOutput.log` to confirm that ScavLib API loaded. You can also run `scavlib status` in the in-game console.

<a name="compatibility"></a>

### Multiplayer compatibility

SLA can be installed on its own or alongside CUCoreLib (CCL) `1.1.x` through `1.2.x`. Players with CCL alone can also join rooms hosted with both SLA and CCL.

*CCL is a mod library developed by jimmyking. You can find its source code in the [CCL repository](https://github.com/jimmyking9999999/CUCoreLib).*

<a name="build"></a>

## Build from source

You’ll need the .NET SDK, the .NET Framework 4.8 Developer Pack, and the full version of the game (`1.0.2`) with BepInEx 5 installed. Open PowerShell in the repository root and change the first line to your game’s installation path.

```powershell
$gamePath = 'C:\Path\To\Casualties Unknown 1.0.2'
dotnet build '.\ScavLib API.sln' -c Release "-p:GamePath=$gamePath"
```

MSBuild reads the game dependencies from `CasualtiesUnknown_Data/Managed` and `BepInEx/core` and writes the Release DLLs to `bin/Release/`.

<a name="mod-development"></a>

## Mod development

Add a reference to `ScavLib API.dll` in your mod project, target `net48`, and declare `[BepInDependency("com.kanisuko.scavlib")]`. If you use types from an optional module directly, reference its DLL too.

Put your item, liquid, and recipe builders in one batch.

```csharp
ContentBatch.Create()
    .Add(recipe)
    .Add(bottle)
    .Add(drink)
    .Submit();
```

SLA waits until the game tables are ready and registers the entries in dependency order. The recipe can reference the bottle and drink from the same batch even if you add it first. If registration fails, the log explains why.

If your mod already uses C# callbacks, you can use the effect compiler to turn supported callbacks marked with `[CompileUseEffect]` into shareable effect rules. [Effect compiler source](tools/ScavLib.EffectCompiler/ScavLib.EffectCompiler.csproj)

## A note on development

This project **uses AI-assisted development** for tasks such as writing code and organizing documentation.

I also contributed to the foundational code, reviewed code and documentation, and took part in testing. People remain responsible for key tasks.

[Casualties Unknown - Orsoniks](https://store.steampowered.com/app/4576490/Casualties_Unknown/)

[CUCoreLib - JimmyKing](https://github.com/jimmyking9999999/CUCoreLib/)

[Creature - Casualties Together](https://github.com/creaturefeaturelarry/casualties-together)

## Contributing

See [CONTRIBUTING](CONTRIBUTING.md) for how to get involved.

## License

ScavLib API is distributed under the MIT license. [LICENSE](LICENSE)
