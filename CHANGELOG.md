# Changelog

[简体中文](CHANGELOG.zh.md)

## 0.11.0.0

This release targets the full version of *Casualties: Unknown*, `1.0.2`.

### Upgrading

- Replace `ScavLib API.dll` and the SLA modules you use together when upgrading. [Installation instructions](README.md#install)
- Multiplayer now uses Casualties Together `5.5.4`. Support for the old KrokMP integration has been removed. SLA can run on its own or alongside CUCoreLib `1.1.x` through `1.2.x`. Clients with CCL alone can also join rooms hosted with both SLA and CCL.
- SLA’s custom data is now stored in the game’s save files.

### For players

- Mod authors can declare that a mod is required on the host only, on the client only, or on both. If a mod required on both ends is missing or its version does not match, players see a notice and can still join.
- Hosts can share items, liquids, sprites, and declarative use effects. Clients with SLA can use the shared content.
- Mod settings can now be saved and synchronized per run. Support for keybind icons, the game’s status bar, and the injury panel has also been expanded.

### For mod authors

- Submit items, liquids, and recipes with `ContentBatch`. SLA registers them in dependency order and logs the mod, content ID, and field when registration fails. Recipes can use stable IDs to distinguish entries with the same formula and different requirements.
- `ModSave` supports run-wide, world, player, limb, and item data. Run-wide data persists across layers, and saved data can be upgraded to a newer version when loaded.
- Added APIs for custom tiles, structures, buildings, and world liquids. Expanded support for traps, item animations, asset loading, and positional sound. The UI module supports defining interfaces and minigames in JSON. The Audio module supports importing compressed audio.
- Items, liquids, recipes, text, and basic buildings can now be reloaded from DLLs.
- The effect compiler converts supported callbacks marked with `[CompileUseEffect]` into SLA effect definitions. These can be used to share drinking, treatment, and item use effects. [Effect compiler source](tools/ScavLib.EffectCompiler/ScavLib.EffectCompiler.csproj)

## 0.10.0

- Added a basic shader API for in-game screen effects.
- Standardized how projects in the solution locate their game dependencies. Set `GamePath` to the game installation directory when building.

See the repository’s Git tags for earlier versions.
