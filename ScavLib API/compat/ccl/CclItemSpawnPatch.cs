using System;
using HarmonyLib;
using ScavLib.item;
using ScavLib.world;
using UnityEngine;

namespace ScavLib.compat.ccl
{
    /// <summary>Runs local SLA spawn callbacks after CUCoreLib initializes the item and its components.</summary>
    [HarmonyPatch(typeof(Item), "Start")]
    [HarmonyAfter(CclContentBackend.PluginGuid)]
    internal static class CclItemSpawnPatch
    {
        private static bool _groundLootScaleBound;

        [HarmonyPostfix]
        private static void Postfix(Item __instance)
        {
            if (__instance != null && CustomItemRegistry.TryGet(__instance.id, out var custom))
                custom.RunSpawnHook(__instance.gameObject);
        }

        internal static void PreserveGroundLootScale()
        {
            var assembly = CclContentBackend.ApiAssembly;
            if (_groundLootScaleBound || assembly == null) return;
            _groundLootScaleBound = true;
            try
            {
                var patches = assembly.GetType("CUCoreLib.Patches.ItemRegistryPatches", throwOnError: true);
                var definition = assembly.GetType("CUCoreLib.Data.CustomItemInfo", throwOnError: true);
                var apply = AccessTools.DeclaredMethod(patches, "ApplyCustomScale", new[] { typeof(Item), definition }) ??
                    throw new MissingMethodException(patches.FullName, "ApplyCustomScale");
                new Harmony("com.kanisuko.scavlib.ccl.structureloot").Patch(apply,
                    prefix: new HarmonyMethod(typeof(CclItemSpawnPatch), nameof(BeforeGroundLootScale)),
                    postfix: new HarmonyMethod(typeof(CclItemSpawnPatch), nameof(AfterGroundLootScale)));
            }
            catch (Exception ex)
            {
                ScavLibPlugin.Log.LogWarning($"[ScavLib] Could not preserve CUCoreLib structure loot scale: {ex.GetBaseException().Message}");
            }
        }

        // CUCoreLib reapplies definition scale during Item.Start and live definition refreshes.
        private static void BeforeGroundLootScale(Item __0, out Vector3? __state)
        {
            __state = null;
            if (__0 && !__0.transform.parent && __0.TryGetComponent<StructureGroundLoot>(out var loot) && !loot.Transferred)
                __state = __0.transform.localScale;
        }

        private static void AfterGroundLootScale(Item __0, Vector3? __state)
        {
            if (__state.HasValue && __0) __0.transform.localScale = __state.Value;
        }
    }
}
