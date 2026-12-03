using System;
using HarmonyLib;
using ScavLib.minigame;

namespace ScavLib.compat.casmp
{
    /// <summary>Keeps local SLA sessions out of Together's native minigame announcements.</summary>
    internal static class TogetherMinigames
    {
        internal static void Initialize()
        {
            if (!TogetherSession.IsAvailable) return;
            var harmony = new Harmony("com.kanisuko.scavlib.together.minigames");
            try
            {
                var together = TogetherSession.Assembly;
                var start = together.GetType("Together.MinigameBase_StartMinigame_MultiplayerPatch", true);
                var end = together.GetType("Together.MinigameBase_EndMinigame_MultiplayerPatch", true);
                harmony.Patch(AccessTools.DeclaredMethod(start, "Postfix",
                    new[] { typeof(MinigameBase), typeof(Minigame), typeof(Item), typeof(bool).MakeByRefType() }),
                    prefix: new HarmonyMethod(typeof(TogetherMinigames), nameof(AnnounceStart)));
                harmony.Patch(AccessTools.DeclaredMethod(end, "Prefix", new[] { typeof(MinigameBase) }),
                    prefix: new HarmonyMethod(typeof(TogetherMinigames), nameof(AnnounceEnd)));
            }
            catch (Exception ex)
            {
                harmony.UnpatchSelf();
                ScavLibPlugin.Log.LogError($"[ScavLib] Together local minigame support could not start: {ex.GetBaseException().Message}");
            }
        }

        private static bool AnnounceStart(Minigame __1) => !Minigames.IsManaged(__1);

        private static bool AnnounceEnd(MinigameBase __0, ref bool __result)
        {
            if (!Minigames.IsManaged(__0.currentMinigame)) return true;
            // Let the original game close its screen without sending a native minigame end packet.
            __result = true;
            return false;
        }
    }
}
