using HarmonyLib;
using ScavLib.liquid;
using ScavLib.recipe;

namespace ScavLib.item.patches
{

    /// <summary>Integrates mod liquids and items with the game's item setup sequence.</summary>
    [HarmonyPatch(typeof(Item), nameof(Item.SetupItems))]
    internal static class ItemSetupItemsPatch
    {
        [HarmonyPrefix]
        private static void Prefix()
        {
            try { CustomLiquidBuilder.FlushPending(); }
            catch (System.Exception ex)
            {
                ScavLibPlugin.Log.LogError(
                    $"[ItemSetupItemsPatch] Liquid flush failed: {ex}");
            }
        }

        [HarmonyPostfix]
        private static void Postfix()
        {
            try
            {
                // Drain builders that were registered before vanilla
                // SetupItems ran. They couldn't resolve their template ItemInfo
                // back then; now that Item.GlobalItems is populated, they can.
                CustomItemBuilder.FlushPending();

                CustomItemRegistry.FlushIntoGlobalItems();
                ItemAdjustments.ApplyCatalog();
                ItemLootPool.InitializePool();
                CustomRecipeRegistry.FlushPending();
            }
            catch (System.Exception ex)
            {
                ScavLibPlugin.Log.LogError(
                    $"[ItemSetupItemsPatch] Item/loot-pool flush failed: {ex}");
            }
        }
    }
}
