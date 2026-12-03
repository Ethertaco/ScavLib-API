using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ScavLib.input.patches
{
    /// <summary>
    /// Postfix on Settings.DefaultSettings — appends a SettingKeybind
    /// for every ScavLib-registered keybind to the list vanilla just
    /// built. Runs every time vanilla rebuilds defaults (LoadSettings,
    /// "Reset to default" button, etc.) so registrations survive
    /// resets without re-injection.
    ///
    /// Default values used here come from the registered
    /// KeyBindDefinition.DefaultKey. The truth-from-disk override
    /// happens later in <see cref="SettingsLoadPostPatch"/>.
    /// </summary>
    [HarmonyPatch(typeof(Settings), nameof(Settings.DefaultSettings))]
    internal static class SettingsDefaultsPatch
    {
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> KeepWindowedDefaults(IEnumerable<CodeInstruction> instructions)
        {
            var native = AccessTools.PropertyGetter(typeof(Screen), nameof(Screen.resolutions));
            var read = AccessTools.DeclaredMethod(typeof(SettingsDefaultsPatch), nameof(ReadResolutions));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(native)) instruction.operand = read;
                yield return instruction;
            }
        }

        private static Resolution[] ReadResolutions()
        {
            var resolutions = Screen.resolutions;
            if (resolutions.Length > 0) return resolutions;
            // Unity can report no display modes while the monitor is asleep or disconnected.
            return new[] { new Resolution { width = Mathf.Clamp(Screen.width, 800, 7680), height = Mathf.Clamp(Screen.height, 600, 2160) } };
        }

        [HarmonyPostfix]
        private static void Postfix(ref List<Setting> __result)
        {
            if (__result == null) return;

            try
            {
                var registry = KeyBindRegistry.Internal_RegistryView;
                if (registry == null || registry.Count == 0) return;

                foreach (var kv in registry)
                {
                    var def = kv.Value;
                    // Skip if vanilla (or a previous registration in
                    // this same call) already added a keybind with the
                    // same name — defensive de-dup.
                    bool exists = false;
                    for (int i = 0; i < __result.Count; i++)
                    {
                        var s = __result[i];
                        if (s is SettingKeybind &&
                            string.Equals(s.name, def.FullId,
                                System.StringComparison.OrdinalIgnoreCase))
                        {
                            exists = true;
                            break;
                        }
                    }
                    if (exists) continue;

                    __result.Add(KeyBindRegistry.BuildSettingKeybind(def));
                }
            }
            catch (System.Exception ex)
            {
                ScavLibPlugin.Log.LogError(
                    $"[SettingsDefaultsPatch] Failed to inject keybinds: {ex}");
            }
        }
    }
}
