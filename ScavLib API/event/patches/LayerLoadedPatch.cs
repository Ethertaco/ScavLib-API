using System.Reflection;
using HarmonyLib;
using ScavLib.event_bus.events;

namespace ScavLib.event_bus.patches
{
    /// <summary>Publishes a layer-loaded event when world generation completes.</summary>
    [HarmonyPatch(typeof(WorldGeneration), "Update")]
    internal static class LayerLoadedPatch
    {
        private static bool _wasGenerating = false;
        private static bool _isFirstLoad = true;

        // cache the FieldInfo once instead of constructing a new
        // Traverse + doing a string field lookup every Update() frame.
        private static readonly FieldInfo _instantiatingWorldField =
            typeof(WorldGeneration).GetField(
                "instantiatingWorld",
                BindingFlags.Instance | BindingFlags.NonPublic);

        [HarmonyPostfix]
        private static void Postfix(WorldGeneration __instance)
        {
            if (__instance == null) return;

            bool instantiating = false;
            if (_instantiatingWorldField != null)
            {
                object raw = _instantiatingWorldField.GetValue(__instance);
                if (raw is bool b) instantiating = b;
            }

            bool isGeneratingNow = __instance.generatingWorld || instantiating;

            if (_wasGenerating && !isGeneratingNow && __instance.worldExists)
            {
                bool isFirst = _isFirstLoad;
                _isFirstLoad = false;

                try
                {
                    world.TileRuntime.UpdateWorld(__instance);
                    world.StructureRuntime.UpdateWorld(__instance);
                    world.WorldLiquidRuntime.UpdateWorld(__instance);
                    EventBus.Post(new LayerLoadedEvent(
                        __instance.biomeDepth,
                        isFirst));
                }
                catch (System.Exception ex)
                {
                    ScavLibPlugin.Log.LogError(
                        $"[LayerLoadedPatch] Failed to post LayerLoadedEvent: {ex}");
                }
            }

            if (!isGeneratingNow && __instance.worldExists) RunStartedPatch.PublishReady(__instance);
            _wasGenerating = isGeneratingNow;
        }

        internal static void ResetState()
        {
            _wasGenerating = false;
            _isFirstLoad = true;
            RunStartedPatch.Clear();
        }
    }
}
