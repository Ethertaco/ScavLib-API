using HarmonyLib;
using ScavLib.event_bus.events;

namespace ScavLib.event_bus.patches
{
    /// <summary>
    /// Posts WorldDestroyedEvent after WorldGeneration.OnDestroy() runs.
    ///
    /// We read biomeDepth from __instance in a Prefix-captured state,
    /// since the field is still valid at the start of OnDestroy and we
    /// want it available in the event payload.
    ///
    /// Also resets LayerLoadedPatch's static state so a new game
    /// session starts cleanly with IsFirstLoad=true.
    /// </summary>
    [HarmonyPatch(typeof(WorldGeneration), "OnDestroy")]
    internal static class WorldDestroyedPatch
    {
        [HarmonyPrefix]
        private static void Prefix(WorldGeneration __instance, out int __state)
        {
            __state = __instance != null ? __instance.biomeDepth : -1;
            world.WorldLiquidRuntime.OnWorldDestroyed(__instance);
        }

        [HarmonyPostfix]
        private static void Postfix(int __state)
        {
            bool wasSaveAndExit = WorldUnloadingPatch.PendingSaveAndExit;
            WorldUnloadingPatch.PendingSaveAndExit = false;

            // Reset layer-detection state so the next session restarts
            // fresh with IsFirstLoad=true.
            LayerLoadedPatch.ResetState();

            try
            {
                EventBus.Post(new WorldDestroyedEvent(__state, wasSaveAndExit));
            }
            catch (System.Exception ex)
            {
                ScavLibPlugin.Log.LogError(
                    $"[WorldDestroyedPatch] Failed to post WorldDestroyedEvent: {ex}");
            }
        }
    }
}
