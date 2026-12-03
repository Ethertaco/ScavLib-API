using HarmonyLib;
using ScavLib.item;
using UnityEngine;

namespace ScavLib.recipe.patches
{
    /// <summary>
    /// Makes the crafting UI show a custom item's sprite for recipes
    /// whose result is a registered custom item.
    ///
    /// Vanilla Recipe.resultSprite does:
    ///   Resources.Load&lt;GameObject&gt;(result.id).GetComponent&lt;SpriteRenderer&gt;().sprite
    /// which throws for a custom id (no such prefab in Resources). We short-
    /// circuit to the registered sprite or fall back to the template sprite.
    /// </summary>
    [HarmonyPatch(typeof(Recipe), nameof(Recipe.resultSprite), MethodType.Getter)]
    internal static class RecipeResultSpritePatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Recipe __instance, ref (Sprite, Color) __result)
        {
            if (__instance?.result == null) return true;
            if (__instance.result.isLiquid) return true; // liquids use vanilla droplet path

            if (!CustomItemRegistry.TryGet(__instance.result.id, out var custom) &&
                !network.RoomContent.TryGetItem(__instance.result.id, out custom)) return true;

            var sprite = custom.Sprite;
            if (sprite == null && PrefabTemplateCache.Resolve(custom.TemplateId) is GameObject prefab &&
                prefab.TryGetComponent<SpriteRenderer>(out var renderer))
                sprite = renderer.sprite;

            __result = (sprite, Color.white);
            return false;
        }
    }
}
