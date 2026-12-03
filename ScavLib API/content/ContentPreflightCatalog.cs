using System;
using System.Collections.Generic;
using HarmonyLib;
using ScavLib.compat.ccl;

namespace ScavLib.content
{
    /// <summary>Snapshots the game's item and recipe tables before the content backends add entries.</summary>
    internal static class ContentPreflightCatalog
    {
        internal static IReadOnlyDictionary<string, ItemInfo> Items { get; private set; }
        internal static Recipe[] Recipes { get; private set; }
        internal static HashSet<string> StartupLiquids { get; private set; }

        internal static void CaptureStartupLiquids()
        {
            if (Liquids.Registry == null) return;
            StartupLiquids = new HashSet<string>(Liquids.Registry.Keys, StringComparer.Ordinal);
            StartupLiquids.RemoveWhere(id => CclContentBackend.ContainsRecipeReference(id, true));
        }

        [HarmonyPatch(typeof(Item), nameof(Item.SetupItems))]
        internal static class CaptureItems
        {
            [HarmonyPostfix]
            [HarmonyBefore(CclContentBackend.PluginGuid)]
            [HarmonyPriority(Priority.First)]
            private static void Postfix()
            {
                if (Item.GlobalItems != null)
                    Items = new Dictionary<string, ItemInfo>(Item.GlobalItems, Item.GlobalItems.Comparer);
            }
        }

        [HarmonyPatch(typeof(global::Recipes), nameof(global::Recipes.SetUpRecipes))]
        internal static class CaptureRecipes
        {
            [HarmonyPostfix]
            [HarmonyBefore(CclContentBackend.PluginGuid)]
            [HarmonyPriority(Priority.First)]
            private static void Postfix()
            {
                Recipes = global::Recipes.recipes?.ToArray();
                recipe.VanillaRecipeEdits.Capture(Recipes);
            }
        }
    }
}
