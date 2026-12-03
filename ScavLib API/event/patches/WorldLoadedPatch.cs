using HarmonyLib;
using ScavLib.event_bus.events;

namespace ScavLib.event_bus.patches
{
    /// <summary>
    /// Posts a WorldLoadedEvent after ConsoleScript.Start() finishes.
    /// At this point the game world is fully initialized and the player
    /// Body is safe to access.
    /// </summary>
    [HarmonyPatch(typeof(ConsoleScript), "Start")]
    internal static class WorldLoadedPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            try
            {
                EventBus.Post(new WorldLoadedEvent());
            }
            catch (System.Exception ex)
            {
                ScavLibPlugin.Log.LogError(
                    $"[WorldLoadedPatch] Failed to post WorldLoadedEvent: {ex}");
            }
        }
    }
}
