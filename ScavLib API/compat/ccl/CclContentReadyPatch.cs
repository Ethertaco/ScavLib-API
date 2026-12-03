using System.Reflection;
using HarmonyLib;
using ScavLib.item;
using ScavLib.liquid;
using ScavLib.recipe;

namespace ScavLib.compat.ccl
{
    /// <summary>Publishes SLA definitions once the game and CUCoreLib have initialized their registries.</summary>
    [HarmonyPatch(typeof(Item), nameof(Item.SetupItems))]
    internal static class CclContentReadyPatch
    {
        [HarmonyPrefix]
        [HarmonyBefore(CclContentBackend.PluginGuid)]
        private static void Prefix() => CustomLiquidBuilder.FlushPending();

        [HarmonyPostfix]
        [HarmonyAfter(CclContentBackend.PluginGuid)]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            CustomItemRegistry.ItemsInitialized = true;
            CustomItemBuilder.FlushPending();
            CclContentBackend.RestoreBatteryDefinitions();
            if (ItemAdjustments.ApplyCatalog() && ItemLootPool.pool != null) ItemLootPool.InitializePool();
            CustomRecipeRegistry.FlushPending();
        }
    }

    [HarmonyPatch]
    internal static class CclLiquidDangerPatch
    {
        private static bool Prepare() => TargetMethod() != null;

        private static MethodBase TargetMethod()
        {
            var registry = CclContentBackend.ApiAssembly?.GetType("CUCoreLib.Registries.LiquidRegistry");
            return registry == null ? null : AccessTools.DeclaredMethod(registry, "InjectSingleLiquid");
        }

        [HarmonyPostfix]
        private static void Postfix(string __0)
        {
            // Keep SLA's local danger flag when CCL rebuilds the liquid entry.
            var dangerList = Liquids.DangerList;
            if (dangerList != null && CustomLiquidRegistry.TryGetIdentity(__0, out var entry) &&
                entry.id == __0 && entry.danger && !dangerList.Contains(__0))
                dangerList.Add(__0);
        }
    }
}
