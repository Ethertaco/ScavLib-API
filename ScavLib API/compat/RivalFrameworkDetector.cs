using BepInEx.Bootstrap;

namespace ScavLib.compat
{
    /// <summary>Warns when a known custom-item framework is installed alongside ScavLib.</summary>
    /// <remarks>
    /// The warning identifies possible duplicate IDs or competing item factories.
    /// ScavLib's fallback spawn patch runs at low priority and handles its registered item IDs.
    /// </remarks>
    internal static class RivalFrameworkDetector
    {
        // Known GUIDs of other frameworks that patch Utils.Create / item id paths.
        private static readonly string[] RivalGuids =
        {
            "com.rushellxyz.rshlib",   // RshLib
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
