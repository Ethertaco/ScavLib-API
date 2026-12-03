using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using ScavLib.bootstrap;
using ScavLib.command;
using ScavLib.compat.casmp;
using ScavLib.compat.ccl;
using ScavLib.i18n;
using ScavLib.mods;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ScavLib
{
    /// <summary>Initializes the ScavLib runtime, its patches, and optional modules.</summary>
    [BepInPlugin("com.kanisuko.scavlib", "ScavLib", Version)]
    [BepInDependency(CclContentBackend.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(TogetherSession.PluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
    public class ScavLibPlugin : BaseUnityPlugin
    {
        public const string Version = "0.11.0";

        public static ScavLibPlugin Instance { get; private set; }

        /// <summary>
        /// Shared log source. Public so feature modules living in their own DLLs can
        /// write through it without taking a back-reference on plugin internals.
        /// </summary>
        public static ManualLogSource Log { get; private set; }

        private Harmony _harmony;

        internal static readonly Dictionary<string, bool> PatchStatus
            = new Dictionary<string, bool>();
        internal static readonly Dictionary<string, string> PatchErrors
            = new Dictionary<string, string>();

        internal const string SelfModName = "ScavLib";

        private void Awake()
        {
            Instance = this;
            Log = base.Logger;
            content.ContentBatch.CaptureGameThread();
            content.HotReload.Initialize();
            development.TogetherTestLauncher.RegisterConfigured(Config);
            assets.ModAssets.Initialize();

            _harmony = new Harmony("com.kanisuko.scavlib");

            string pluginDir = Path.GetDirectoryName(Info.Location);

            CclContentBackend.Initialize(_harmony);
            content.ContentPreflightCatalog.CaptureStartupLiquids();
            Log.LogInfo($"[ScavLib] Content backend: {CclContentBackend.Description}.");
            TogetherSession.Initialize();
            ApplyPatchesIndividually();
            world.TileRuntime.Available = PatchStatus.TryGetValue(nameof(world.TileWorldPatch), out bool tilePatch) && tilePatch;
            world.WorldLiquidRuntime.Available = PatchStatus.TryGetValue(nameof(world.WorldLiquidPatch), out bool liquidPatch) && liquidPatch;
            world.NativeFluidRuntime.GridMirrorReady = PatchStatus.TryGetValue(nameof(world.WorldLiquidNativeGridScope), out bool fluidGrid) && fluidGrid;
            world.PlaceableNativeDamage.Install();
            world.WorldBuildings.BindCcl(_harmony);
            item.patches.ItemEconomyPatches.Install();
            item.ItemEconomy.Initialize();
            item.BandageRecovery.Initialize();
            item.ItemVisualSave.Initialize();
            liquid.CustomLiquidBuilder.FlushPending();
            TogetherMessages.Initialize();
            TogetherWorldAudio.Initialize();
            TogetherMinigames.Initialize();
            TogetherSpriteEffects.Initialize();
            network.ModNetwork.Initialize();
            TogetherRoomSync.Initialize();
            TogetherBodyAnimations.Initialize();
            TogetherWorldLiquids.Initialize();
            NativeTogetherContent.Initialize();
            TogetherBatterySync.Initialize();
            TogetherRecipeVariants.Initialize();
            TogetherCraftEvents.Initialize();
            TogetherStatusSync.Initialize();
            TogetherWorldSave.Initialize();
            TogetherTraderStock.Initialize();
            TogetherPlaceables.Initialize();

            CommandRegistry.Init();

            // Discover and initialize feature modules (GUI, etc.). The core does not
            // reference any module directly; the host finds them by reflection, which
            // is what keeps the core/module assembly references one-directional.
            var moduleCtx = new ScavLibModuleContext
            {
                Harmony = _harmony,
                Log = Log,
                Version = Version,
                PluginDir = pluginDir,
                UsesExternalContentBackend = CclContentBackend.Selected
            };
            ScavLibModuleHost.DiscoverAndInit(moduleCtx);

            compat.RivalFrameworkDetector.CheckAndWarn();

            UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnFirstSceneLoaded;

            // Auto-register ScavLib's own i18n.
            try
            {
                LocaleManager.RegisterString(Info.Metadata.GUID, "sla.modsettings.reset", "Restore defaults");
                LocaleManager.RegisterString(Info.Metadata.GUID, "sla.modsettings.capture", "Press a key (Esc cancels, Delete clears)");
                LocaleManager.AutoRegister(Info.Metadata.GUID, pluginDir);
                LocaleManager.DiscoverStandalonePacks(Path.Combine(Paths.ConfigPath, "ScavLib", "Locales"),
                    Path.Combine(Paths.PluginPath, "ScavLibLocales"));
            }
            catch (System.Exception ex)
            {
                Log.LogError($"[ScavLib] Failed to initialize self-i18n: {ex.Message}");
            }

            ModRegistry.Register(new ModInfo(
                SelfModName,
                Version,
                "Base API library for Scav Prototype mods.",
                "Kanisuko / QinShenYu"
            ));

            // Register the library's own console command.
            CommandRegistry.TryRegister(new ScavLibCommand(), SelfModName, out _);

            Log.LogInfo($"ScavLib {Version} loaded successfully.");
        }

        private void Update()
        {
            TogetherStatusSync.Tick();
            TogetherRecipeVariants.Tick();
        }

        private void OnFirstSceneLoaded(
            UnityEngine.SceneManagement.Scene scene,
            UnityEngine.SceneManagement.LoadSceneMode mode)
        {
            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnFirstSceneLoaded;
            Log.LogInfo($"[ScavLib] First scene '{scene.name}' loaded — spawning input host.");
            SpawnInputHosts();
            DevelopmentHost.Spawn();
        }

        private void ApplyPatchesIndividually()
        {
            var patchTypes = new System.Type[]
            {
                typeof(command.CommandRegistryPatch),
                typeof(event_bus.patches.WorldLoadedPatch),
                typeof(event_bus.patches.LayerLoadedPatch),
                typeof(event_bus.patches.RunStartedPatch),
                typeof(event_bus.patches.WorldDestroyedPatch),
                typeof(event_bus.patches.WorldUnloadingContinueRunPatch),
                typeof(event_bus.patches.WorldUnloadingSaveAndExitPatch),
                typeof(event_bus.patches.ItemMovementPatch),
                typeof(event_bus.patches.InventoryTransactionPatch),
                typeof(event_bus.patches.RestoreInventoryEventsPatch),
                typeof(event_bus.patches.ItemUseEvents),
                typeof(event_bus.patches.FoodEatenPatch),
                typeof(event_bus.patches.LiquidDrinkEvents),
                typeof(event_bus.patches.WearableEvents),
                typeof(event_bus.patches.ItemPointerEvents),
                typeof(event_bus.patches.BodyActionEvents),
                typeof(event_bus.patches.BodyHealedPatch),
                typeof(event_bus.patches.LimbTreatmentEvents),
                typeof(event_bus.patches.CraftEventPatches),
                typeof(event_bus.patches.CraftResultSpawnPatch),
                typeof(item.patches.BatteryUnloadPatch),
                typeof(item.patches.NativeFlashlightPatch),
                typeof(item.patches.RoomItemPatches),
                typeof(item.patches.AdvancedItemPatches.ConfigureAdvancedItemPatch),
                typeof(item.patches.AdvancedItemPatches.AdvancedGunTriggerPatch),
                typeof(item.patches.AdvancedItemPatches.ConfigureBatteryPatch),
                typeof(item.patches.AdvancedItemPatches.AdvancedWearablePositionPatch),
                typeof(item.patches.NativeItemArtPatches),
                typeof(item.patches.MetamorphicDrops),
                typeof(item.BandageRecovery),
                typeof(liquid.ContainerLiquidPatches.CanRandomLiquidPatch),

                typeof(i18n.LocalePatches),
                typeof(i18n.GameDialogue.ObserveDialogue),

                // keybind API
                typeof(input.patches.SettingsDefaultsPatch),
                typeof(input.patches.SettingsLoadPostPatch),
                typeof(input.patches.SettingsMenuTabPatch),
                typeof(config.ModSettingsMenuPatch),
                typeof(config.RunSettingsMenuPatch),
                typeof(minigame.Minigames.MinigameEndPatch),
                typeof(minigame.Minigames.MinigameInteractionPatch),
                typeof(minigame.Minigames.AttachedMinigameUpdatePatch),
                typeof(save.patches.NativeItemSavePatch),
                typeof(save.patches.NativeItemLoadPatch),
                typeof(save.patches.NativeGlobalSavePatch),
                typeof(status.StatusMoodlePatch),
                typeof(status.WoundViewStatusPatch),
                typeof(assets.BodyAnimationVisualPatch),
                typeof(status.StatusClockPatch),
                typeof(status.DeadBodyStatusPatch),
                typeof(status.BodyStatPatches.MovementStatPatch),
                typeof(status.BodyStatPatches.JumpStatPatch),
                typeof(status.BodyStatPatches.PeriodicStatPatch),
                typeof(status.BodyStatPatches.PainStatPatch),
                typeof(status.BodyStatPatches.CirculationStatPatch),
                typeof(world.PlaceableWorldPatch),
                typeof(world.TileWorldPatch),
                typeof(world.WorldLiquidPatch),
                typeof(world.WorldLiquidNativeGridScope),
                typeof(world.PlaceableImpactPatch),
                typeof(world.WorldLiquidWetPatch),
                typeof(world.PlaceableToggleInputPatch),
                typeof(recipe.patches.RecipesSetUpRecipesPatch),
                typeof(recipe.patches.RecipeVisibilityPatch),
                typeof(recipe.patches.RecipeTryCraftPatch),
                typeof(recipe.patches.BlueprintRecipePatch),
                typeof(recipe.patches.RecipeTryMakePatch),
                typeof(recipe.patches.NativeCategorySelectionPatch),
                typeof(recipe.patches.RefreshCraftingTabsPatch),
                typeof(recipe.patches.FilterCraftingTabsPatch),
                typeof(content.ContentPreflightCatalog.CaptureItems),
                typeof(content.ContentPreflightCatalog.CaptureRecipes),
                typeof(liquid.ContainerLiquidPatches.DrinkLiquidPatch),
                typeof(liquid.ContainerLiquidPatches.TopicalLiquidPatch),
                typeof(liquid.ContainerLiquidPatches.InjectedLiquidPatch),
            };

            var contentPatches = CclContentBackend.Selected
                ? new[] { typeof(CclContentReadyPatch), typeof(CclNetworkSnapshotPatch), typeof(CclRoomItemRuntimePatch), typeof(CclRoomItemSpawnPatch),
                    typeof(CclItemSpawnPatch), typeof(CclRecipeResultPatch), typeof(CclNativeItemTemplatePatch),
                    typeof(CclLiquidDangerPatch), typeof(item.CclItemAdjustmentPatch), typeof(recipe.CclRecipeEditArrivalPatch) }
                : new[]
                {
                    typeof(item.patches.ItemSetupItemsPatch),
                    typeof(item.patches.UtilsCreatePatch.PosRot),
                    typeof(item.patches.UtilsCreatePatch.Parented),
                    typeof(item.patches.ConsoleSpawnAutofillPatch),
                    typeof(recipe.patches.RecipeResultSpritePatch),
                    typeof(liquid.ContainerLiquidPatches.BarrelRandomLiquidPatch),
                };

            ApplyPatchGroup(contentPatches);
            ApplyPatchGroup(patchTypes);
        }

        private void ApplyPatchGroup(System.Type[] patchTypes)
        {
            foreach (var t in patchTypes)
            {
                string name = t.Name;
                try
                {
                    _harmony.PatchAll(t);
                    PatchStatus[name] = true;
                }
                catch (System.Exception ex)
                {
                    PatchStatus[name] = false;
                    PatchErrors[name] = ex.Message;
                    Log.LogError(
                        $"[ScavLib] Patch '{name}' failed to apply: {ex.Message}. " +
                        $"Dependent functionality will be disabled, but the rest of " +
                        $"ScavLib will continue to operate.");
                }
            }
        }

        // Spawns the core-owned scene hosts. Currently only KeyBindHost (input);
        // the GUI hosts moved to GuiModule. This shrinks further when input is split.
        private void SpawnInputHosts()
        {
            try
            {
                input.KeyBindHost.EnsureSpawned();
                PatchStatus["KeyBindHost"] = true;
            }
            catch (System.Exception ex)
            {
                PatchStatus["KeyBindHost"] = false;
                PatchErrors["KeyBindHost"] = ex.Message;
                Log.LogError($"[ScavLib] Failed to spawn KeyBindHost: {ex.Message}.");
            }
        }
    }
}
