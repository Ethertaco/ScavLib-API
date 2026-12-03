using HarmonyLib;
using UnityEngine;

namespace TrapLib.Patches;

/// <summary>Resolves registered trap prefabs by ID for the game's resource loader.</summary>
[HarmonyPatch(typeof(Resources), "Load", typeof(string), typeof(System.Type))]
internal static class ResourcesLoadPatch
{
    private static bool Prefix(string path, System.Type systemTypeInstance, ref Object __result)
    {
        if (systemTypeInstance != typeof(GameObject)) return true;
        if (!TrapRegistry.Entries.TryGetValue(path, out var entry)) return true;

        var prefab = TrapRegistry.GetOrCreatePrefab(entry.type, entry.config);
        if (prefab != null)
        {
            __result = prefab;
            return false;
        }
        return true;
    }
}
