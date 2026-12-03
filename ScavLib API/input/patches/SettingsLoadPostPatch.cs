using HarmonyLib;
using UnityEngine;

namespace ScavLib.input.patches
{
    /// <summary>
    /// Postfix on Settings.LoadSettings — runs AFTER vanilla has:
    ///   1. rebuilt defaults (with our keybinds injected by
    ///      SettingsDefaultsPatch);
    ///   2. overlaid values from settings.json;
    ///   3. called ApplyAll → SettingKeybind.Apply → KeyBinds.CacheBind
    ///      for every registered keybind.
    ///
    /// We then walk the ScavLib registry and overwrite each entry's
    /// value from <c>scavlib/mods/&lt;owner&gt;/keybinds.json</c> if the file has
    /// a stored value. This makes the truth file authoritative — a
    /// player who customized a key, uninstalled the mod, then
    /// reinstalled it, will see their customization restored even
    /// though vanilla settings.json has long since lost the row.
    ///
    /// During the override we set <see cref="KeyBindRegistry.SuppressApplySave"/>
    /// so SettingKeybind.apply does NOT echo the same value back to
    /// disk (avoids a redundant write per registered keybind on every
    /// game launch).
    /// </summary>
    [HarmonyPatch(typeof(Settings), nameof(Settings.LoadSettings))]
    internal static class SettingsLoadPostPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            if (Settings.settings == null) return;

            KeyBindRegistry.SuppressApplySave = true;
            try
            {
                var registry = KeyBindRegistry.Internal_RegistryView;
                if (registry == null) return;

                foreach (var kv in registry)
                {
                    var def = kv.Value;
                    if (!ModKeybindStore.TryGet(def.OwnerModName, def.LocalId, out KeyCode truth))
                        continue;

                    // Find the matching SettingKeybind that vanilla just
                    // (re)constructed and overlaid — overwrite to truth.
                    foreach (var s in Settings.settings)
                    {
                        if (s is SettingKeybind sk &&
                            string.Equals(sk.name, def.FullId,
                                System.StringComparison.OrdinalIgnoreCase))
                        {
                            sk.value = truth;
                            sk.Apply(); // CacheBind into KeyBinds; save is suppressed.
                            break;
                        }
                    }
                }
            }
            catch (System.Exception ex)
            {
                ScavLibPlugin.Log.LogError(
                    $"[SettingsLoadPostPatch] Failed to overlay truth values: {ex}");
            }
            finally
            {
                KeyBindRegistry.SuppressApplySave = false;
            }
        }
    }
}
