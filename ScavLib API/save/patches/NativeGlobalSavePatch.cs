using HarmonyLib;

namespace ScavLib.save.patches
{
    /// <summary>Initializes the run after vanilla load or Together's room-state read.</summary>
    [HarmonyPatch(typeof(WorldGeneration), "Start")]
    internal static class NativeGlobalSavePatch
    {
        [HarmonyPostfix]
        private static void Postfix(WorldGeneration __instance) => ModSave.InitializeGlobal(__instance);
    }
}
