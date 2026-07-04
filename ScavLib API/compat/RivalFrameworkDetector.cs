using BepInEx.Bootstrap;

namespace ScavLib.compat
{
    /// <summary>
    /// 0.7.0: Detect-and-warn for coexisting custom-item frameworks.
    ///
    /// We do NOT try to "fix" cross-framework conflicts — RshLib itself documents
    /// that two independent item frameworks patching the same global entry point
    /// cannot be reconciled. Our job here is to make the situation LOUD in logs so
    /// a bug report instantly reveals the cause.
    ///
    /// ScavLib's own mitigation is structural, not detective:
    ///   • Utils.Create is patched at Priority.Low (rivals run first).
    ///   • We only return false for ids WE registered (no blanket interception).
    ///   • We never patch Body / Recipe.fullName / SaveSystem / BuildingEntity,
    ///     keeping the smallest possible compatibility surface.
    /// </summary>
    internal static class RivalFrameworkDetector
    {
        // Known GUIDs of other frameworks that patch Utils.Create / item id paths.
        private static readonly string[] RivalGuids =
        {
            "com.rushellxyz.rshlib",   // RshLib
            // Add more as discovered. (Casualties XL guid unknown; left out.)
        };

        internal static void CheckAndWarn()
        {
            foreach (var guid in RivalGuids)
            {
                if (Chainloader.PluginInfos.ContainsKey(guid))
                {
                    ScavLibPlugin.Log.LogWarning(
                        $"[ScavLib] Detected a coexisting custom-item framework " +
                        $"'{guid}'. ScavLib runs its spawn patch at low priority and " +
                        $"only handles its own ids, but cross-framework conflicts " +
                        $"(duplicate ids, mutually exclusive Utils.Create overrides) " +
                        $"cannot be auto-resolved. If custom items misbehave, this " +
                        $"coexistence is the likely cause. Mention this log line in " +
                        $"any bug report.");
                }
            }
        }
    }
}
