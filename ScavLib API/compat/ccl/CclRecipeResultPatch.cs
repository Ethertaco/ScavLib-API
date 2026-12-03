using System.Reflection;
using HarmonyLib;
using ScavLib.item;
using ScavLib.recipe;

namespace ScavLib.compat.ccl
{
    /// <summary>Keeps the game's result rules for SLA recipes while CCL supplies their item prefabs.</summary>
    [HarmonyPatch]
    internal static class CclRecipeResultPatch
    {
        private static bool Prepare() => CclContentBackend.UnavailableReason == null;

        private static MethodBase TargetMethod() => CclContentBackend.FindRecipeResultPrefix();

        [HarmonyPrefix]
        private static bool Prefix(RecipeResult __0, ref bool __result)
        {
            if (__0 == null || __0.isLiquid || !CustomRecipeRegistry.UsesNativeResultRules(__0) ||
                (!CustomItemRegistry.Contains(__0.id) && !network.RoomContent.TryGetItem(__0.id, out _)))
                return true;

            // CCL's Utils.Create fallback can spawn the item for the original RecipeResult method.
            __result = true;
            return false;
        }
    }
}
