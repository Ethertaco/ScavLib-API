using System;
using System.Reflection;
using HarmonyLib;
using KrokoshaCasualtiesMP;
using ScavLib.item;
using UnityEngine;

namespace ScavLib.compat.krokmp
{
    /// <summary>
    /// Prefix on KrokMP's <c>NewCoolerObjectPacketWriteReadSystem.LoadObjectResource</c>.
    /// The target type is <c>internal</c>, so we cannot name it at compile time
    /// across assemblies; <see cref="TargetMethod"/> resolves it reflectively
    /// via <see cref="AccessTools"/>. Harmony binds by MethodBase identity, so
    /// the type's visibility does not matter at runtime.
    /// <para>For custom item IDs we instantiate the cached template, inject
    /// <c>Item.id</c> and <see cref="CustomItemTag"/>, then return the
    /// GameObject. KrokMP's caller (<c>LoadResourceAndCheckIgnore</c>) registers
    /// it into <see cref="NetObjectRegistry"/>, attaches the tracker, and applies
    /// the first packet — so the old manual <c>_RegisterGO</c> / <c>ApplyDirect</c>
    /// dance is gone.</para>
    /// </summary>
    [HarmonyPatch]
    internal static class KrokMpGoSyncPatch
    {
        private static MethodBase TargetMethod()
        {
            var t = AccessTools.TypeByName(
                "KrokoshaCasualtiesMP.NewCoolerObjectPacketWriteReadSystem");
            if (t == null)
            {
                ScavLibPlugin.Log.LogWarning(
                    "[KrokMpGoSyncPatch] NewCoolerObjectPacketWriteReadSystem not found; " +
                    "custom items will not be visible to remote KrokMP clients.");
                return null;
            }
            var m = AccessTools.Method(t, "LoadObjectResource");
            if (m == null)
            {
                ScavLibPlugin.Log.LogWarning(
                    "[KrokMpGoSyncPatch] LoadObjectResource(string, in Vector2) not found.");
            }
            return m;
        }

        private static bool Prefix(string resourceid, ref Vector2 pos,
                                   ref GameObject __result)
        {
            if (!CustomItemRegistry.TryGet(resourceid, out CustomItem custom))
                return true;

            var template = PrefabTemplateCache.Resolve(custom.TemplateId);
            if (template == null)
            {
                ScavLibPlugin.Log.LogError(
                    $"[KrokMpGoSyncPatch] Cannot resolve template " +
                    $"'{custom.TemplateId}' for custom id '{resourceid}'.");
                __result = null;
                return false;
            }

            var go = UnityEngine.Object.Instantiate(template, pos, Quaternion.identity) as GameObject;
            if (go == null) { __result = null; return false; }

            if (go.TryGetComponent<Item>(out var itemComp))
                itemComp.id = resourceid;

            var tag = go.AddComponent<CustomItemTag>();
            tag.CustomItemId = resourceid;
            tag.Owner = custom.Owner;

            if (custom.OnSpawn != null)
            {
                try { custom.OnSpawn(go); }
                catch (Exception e)
                {
                    ScavLibPlugin.Log.LogError(
                        $"[KrokMpGoSyncPatch] OnSpawn for '{resourceid}' threw: {e}");
                }
            }

            __result = go;
            return false;
        }
    }
}
