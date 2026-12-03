using HarmonyLib;

using ScavLib.compat.ccl;

namespace ScavLib.recipe.patches
{
    /// <summary>
    /// Appends queued custom recipes after vanilla Recipes.SetUpRecipes
    /// has built Recipes.recipes. Recipes.recipes is a public static list, so no
    /// internal Recipe patching is required.
    /// </summary>
    [HarmonyPatch(typeof(Recipes), nameof(Recipes.SetUpRecipes))]
    internal static class RecipesSetUpRecipesPatch
    {
        [HarmonyPostfix]
        [HarmonyAfter(CclContentBackend.PluginGuid)]
        private static void Postfix()
        {
            try
            {
                CustomRecipeRegistry.OnRecipeListReady();
            }
            catch (System.Exception ex)
            {
                ScavLibPlugin.Log.LogError(
                    $"[RecipesSetUpRecipesPatch] Failed to flush custom recipes: {ex}");
            }
        }
    }
}
