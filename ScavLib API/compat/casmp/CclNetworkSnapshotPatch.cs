using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using ScavLib.compat.ccl;
using ScavLib.item;
using ScavLib.network;
using ScavLib.recipe;

namespace ScavLib.compat.casmp
{
    /// <summary>Prepares local definitions before CCL merges the host's first content snapshot.</summary>
    [HarmonyPatch]
    internal static class CclNetworkSnapshotPatch
    {
        private static bool Prepare() => CclContentBackend.UnavailableReason == null &&
            TogetherSession.IsLoaded;

        private static MethodBase TargetMethod() => CclContentBackend.ApiAssembly
            .GetType("CUCoreLib.Networking.MultiplayerSyncRegistry", throwOnError: true)
            .GetMethod("ApplySnapshotInternal", BindingFlags.Static | BindingFlags.NonPublic);

        private static void Prefix()
        {
            // Late join can receive content before the first native world setup.
            if (Item.GlobalItems == null && (CustomItemBuilder.HasPending || CustomRecipeRegistry.PendingCount != 0))
                Item.SetupItems();
            if (Recipes.recipes == null && CustomRecipeRegistry.PendingCount != 0)
                Recipes.SetUpRecipes();
        }

        private static void Postfix()
        {
            CclContentBackend.RestoreBatteryDefinitions();
            if (!RoomContent.IsReady) return;
            liquid.ContainerLiquidPatches.RefreshRoomEffects();
            RoomContent.InjectItems();
            RoomContent.PruneNativeLoot();
        }
    }

    [HarmonyPatch]
    internal static class CclRoomItemRuntimePatch
    {
        private static bool Prepare() => CclContentBackend.ApiAssembly != null && TogetherSession.IsLoaded;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            var assembly = CclContentBackend.ApiAssembly;
            var registry = assembly.GetType("CUCoreLib.Registries.ItemRegistry", throwOnError: true);
            var definition = assembly.GetType("CUCoreLib.Data.CustomItemInfo", throwOnError: true);
            yield return AccessTools.DeclaredMethod(registry, "TryGetCustomInfo", new[] { typeof(Item), definition.MakeByRefType() });
            var patches = assembly.GetType("CUCoreLib.Patches.ItemRegistryPatches", throwOnError: true);
            yield return AccessTools.DeclaredMethod(patches, "ApplyCustomItemRuntime");
        }

        // Room instances already have native components and SLA's declared profile.
        private static bool Prefix(Item __0) => __0 == null || !__0.TryGetComponent<CustomItemTag>(out var tag) ||
            tag.RoomItemInfo == null || tag.CustomItemId != __0.id;
    }

    [HarmonyPatch]
    internal static class CclRoomItemSpawnPatch
    {
        private static bool Prepare() => CclContentBackend.ApiAssembly != null && TogetherSession.IsLoaded;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            var assembly = CclContentBackend.ApiAssembly;
            var together = assembly.GetType("CUCoreLib.Patches.KrokMpCompatibilityPatches", throwOnError: true);
            yield return AccessTools.DeclaredMethod(together, "InstantiateResource_Prefix");
            var factory = assembly.GetType("CUCoreLib.Patches.UtilsCreatePatches", throwOnError: true);
            yield return AccessTools.DeclaredMethod(factory, "CreateItemFallback");
        }

        private static bool Prefix(string __0, MethodBase __originalMethod, ref bool __result)
        {
            if (!RoomContent.TryGetItem(__0, out _) &&
                (__originalMethod.Name != "InstantiateResource_Prefix" || !TogetherRoomSync.WaitsForRoomItem(__0))) return true;

            // HarmonyX can still run the CCL fallback after SLA has produced a native instance.
            __result = true;
            return false;
        }
    }
}
