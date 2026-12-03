using System;
using System.Reflection;
using HarmonyLib;
using ScavLib.event_bus.patches;

namespace ScavLib.compat.casmp
{
    /// <summary>Observes Together's host receipt without changing its crafting rules.</summary>
    internal static class TogetherCraftEvents
    {
        private static FieldInfo _accepted;

        internal static void Initialize()
        {
            var together = TogetherSession.Assembly;
            if (together == null) return;

            var harmony = new Harmony("com.kanisuko.scavlib.together.craft-events");
            try
            {
                var commit = AccessTools.DeclaredMethod(together.GetType("Together.CraftCommit", true), "Commit",
                    new[] { together.GetType("Together.NetBody", true), typeof(uint), typeof(uint), typeof(Recipe), typeof(ushort[]) });
                var spawn = AccessTools.DeclaredMethod(together.GetType("Together.PlayerCamera_TryCraft_MultiplayerPatch", true),
                    "RecipeResult_SpawnResult", new[] { typeof(int), typeof(RecipeResult), typeof(Body) });
                _accepted = commit == null ? null : AccessTools.Field(commit.ReturnType, "accepted");
                if (_accepted?.FieldType != typeof(bool) || spawn == null)
                    throw new MissingMethodException("Together's crafting receipt or result generator is unavailable.");
                harmony.Patch(commit, prefix: Patch(nameof(BeginCommit)), finalizer: Patch(nameof(EndCommit)));
                harmony.Patch(spawn, prefix: Patch(nameof(EnterResult)), finalizer: Patch(nameof(LeaveResult)));
            }
            catch (Exception ex)
            {
                harmony.UnpatchSelf();
                ScavLibPlugin.Log.LogWarning($"[ScavLib] Together crafting events are unavailable: {ex.GetBaseException().Message}");
            }
        }

        private static HarmonyMethod Patch(string name) => new HarmonyMethod(typeof(TogetherCraftEvents), name);

        private static void BeginCommit(Recipe __3, out CraftObservation __state) =>
            __state = CraftObservation.Begin(__3, null);

        private static void EndCommit(object __result, CraftObservation __state, Exception __exception) =>
            __state?.Finish(__exception == null && __result != null && _accepted.GetValue(__result) is true);

        private static void EnterResult(RecipeResult __1, Body __2, out (CraftObservation Frame, bool Previous) __state)
        {
            var frame = CraftObservation.EnterResult(__1, __2, out bool previous);
            __state = (frame, previous);
        }

        private static void LeaveResult((CraftObservation Frame, bool Previous) __state) =>
            __state.Frame?.LeaveResult(__state.Previous);
    }
}
