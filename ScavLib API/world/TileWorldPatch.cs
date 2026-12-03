using System;
using HarmonyLib;
using ScavLib.assets;
using ScavLib.compat.casmp;
using UnityEngine;

namespace ScavLib.world
{
    [HarmonyPatch]
    internal static class TileWorldPatch
    {
        internal const string AssetStepPrefix = "scavlib.asset-step:";

        [HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.RandomStepSound))]
        [HarmonyPrefix]
        private static bool AssetFootstep(ref string __0, ref AudioClip __result)
        {
            if (__0 == null || !__0.StartsWith(AssetStepPrefix, StringComparison.Ordinal)) return true;
            int separator = __0.IndexOf(':', AssetStepPrefix.Length);
            if (separator >= 0 && ModAssets.TryGet(__0.Substring(AssetStepPrefix.Length, separator - AssetStepPrefix.Length),
                __0.Substring(separator + 1), out __result)) return false;
            // Native RandomStepSound indexes the footstep table directly.
            __0 = "Rock";
            return true;
        }

        [HarmonyPatch(typeof(WorldGeneration), "Update")]
        [HarmonyPostfix]
        [HarmonyPriority(Priority.First)]
        private static void Update(WorldGeneration __instance)
        {
            TileRuntime.UpdateWorld(__instance);
            StructureRuntime.UpdateWorld(__instance);
            StructureRuntime.SeatNativeReplicas();
            WorldLiquidRuntime.UpdateWorld(__instance);
            item.ItemEconomy.Tick(__instance);
            TogetherTiles.Tick();
        }

        [HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.GetBlock), typeof(Vector2Int))]
        [HarmonyPostfix]
        private static void ReadTile(WorldGeneration __instance, Vector2Int __0, ref ushort __result)
        {
            if (TileRuntime.TryGetVisibleIndex(__instance, __0, out ushort index)) __result = index;
        }

        [HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.GetBlockInfo))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool ReadDefinition(ushort __0, ref BlockInfo __result)
        {
            if (!TileRuntime.TryGetSlot(__0, out var definition)) return true;
            var info = definition.Info;
            __result = new BlockInfo
            {
                name = info.name, health = info.health, metallic = info.metallic, noVariation = info.noVariation,
                hitsound = info.hitsound, stepsound = info.stepsound, slippery = info.slippery,
                toxicity = info.toxicity, sleep = info.sleep
            };
            return false;
        }

        [HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.SetBlock), typeof(Vector2Int), typeof(ushort))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool WriteTile(WorldGeneration __instance, Vector2Int __0, ref ushort __1) =>
            RewriteTile(__instance, __0, ref __1);

        [HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.SetBlockNoUpdate))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool WriteTileNoUpdate(WorldGeneration __instance, Vector2Int __0, ref ushort __1) =>
            RewriteTile(__instance, __0, ref __1);

        private static bool RewriteTile(WorldGeneration world, Vector2Int position, ref ushort index)
        {
            bool rewritten = TileRuntime.ObserveNativeWrite(world, position, ref index);
            if (!rewritten && TileRuntime.TryGetSlot(index, out _)) return false;
            return true;
        }

        [HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.UpdateChunk))]
        [HarmonyPostfix]
        private static void PaintChunk(WorldGeneration __instance, Vector2Int __0) =>
            TileRuntime.RestoreVisuals(__instance, __0);

        [HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.UpdateAllBackgroundColors))]
        [HarmonyPostfix]
        private static void RecolorBackground(WorldGeneration __instance) => TileRuntime.RefreshBackgroundColor(__instance);

        [HarmonyPatch(typeof(FluidManager), nameof(FluidManager.Swap))]
        [HarmonyPostfix]
        private static void TrackMovingFluid(FluidManager __instance, Vector2Int __0, Vector2Int __1, bool __runOriginal)
        {
            if (__runOriginal) NativeFluidRuntime.OnSwap(__instance, __0, __1);
        }

        [HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.DamageBlock), typeof(Vector2Int),
            typeof(float), typeof(bool), typeof(bool), typeof(bool))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool Damage(WorldGeneration __instance, Vector2Int __0, float __1, bool __2, bool __3, bool __4) =>
            !TileRuntime.HandleNativeDamage(__instance, __0, __1, __2, __3, __4);
    }
}
