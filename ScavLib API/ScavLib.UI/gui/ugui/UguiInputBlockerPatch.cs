using HarmonyLib;
using UnityEngine;

namespace ScavLib.gui.ugui
{
    /// <summary>
    /// Intercepts PlayerCamera.HandleStartDragging for windows that block game input.
    /// This keeps clicks on those windows from reaching the game world.
    ///
    /// Skip the original method when the pointer hits a visible window with BlockGameInput enabled.
    /// UIUtil.IsPointerOverUIElement() checks the window's UI hierarchy.
    /// </summary>
    [HarmonyPatch(typeof(PlayerCamera), "HandleStartDragging")]
    internal static class UguiInputBlockerPatch
    {
        [HarmonyPrefix]
        private static bool Prefix()
        {
            if (!UguiWindowBase.AnyBlockingWindowVisible())
                return true; // No blocking window is active.

            if (UIUtil.IsPointerOverUIElement())
                return false; // Consume the world pickup click when the pointer is over the UI.

            return true; // Allow world input when the pointer is outside the blocking window.
        }
    }
}
