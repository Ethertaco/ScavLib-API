using HarmonyLib;
using UnityEngine;

namespace ScavLib.world
{
    /// <summary>Offers SLA placeables through the native world hover and item interaction control.</summary>
    [HarmonyPatch]
    internal static class PlaceableToggleInputPatch
    {
        [HarmonyPrefix]
        [HarmonyPatch(typeof(PlayerCamera), "HandleWorldHover")]
        private static bool FindWorldPlaceable(PlayerCamera __instance, ref UsableObject __0, ref int ___cursor)
        {
            if (!Application.isFocused || Camera.main == null) return true;
            var placeable = PlaceableRuntime.FindUsable(__instance.body, Camera.main.ScreenToWorldPoint(Input.mousePosition));
            if (placeable == null) return true;

            __0 = placeable.Usable;
            ___cursor = 4;
            GlobalDark.main.SetTooltip((placeable.Definition.Name, placeable.UsePrompt));
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(PlayerCamera), "TryPickupFromWorld")]
        private static bool UseWorldPlaceable(UsableObject __0)
        {
            if (__0 == null || !__0.TryGetComponent<PlacedWorldObject>(out var placeable)) return true;
            placeable.TryUse();
            return false;
        }
    }
}
