using HarmonyLib;
using ScavLib.event_bus.events;

namespace ScavLib.event_bus.patches
{
    [HarmonyPatch(typeof(WorldGeneration), "Start")]
    internal static class RunStartedPatch
    {
        private static WorldGeneration _pending;
        private static bool _loadedSave;

        [HarmonyPostfix]
        private static void Postfix(WorldGeneration __instance)
        {
            // World.Start calls TryLoadGame. Its completed flag also reflects Together's save path.
            _pending = __instance;
            _loadedSave = SaveSystem.loadedRun;
        }

        internal static void PublishReady(WorldGeneration world)
        {
            var body = PlayerCamera.main?.body;
            if (_pending != world || world != WorldGeneration.world || !body) return;
            _pending = null;
            if (EventBus.IsObserved<RunStartedEvent>())
                EventBus.Post(new RunStartedEvent(world, body, _loadedSave));
        }

        internal static void Clear() => _pending = null;
    }
}
