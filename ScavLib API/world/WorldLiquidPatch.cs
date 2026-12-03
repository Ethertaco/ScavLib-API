using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using System.Reflection;
using HarmonyLib;
using ScavLib.compat.casmp;
using ScavLib.compat.ccl;
using UnityEngine;

namespace ScavLib.world
{
    [HarmonyPatch]
    internal static class WorldLiquidPatch
    {
        [System.ThreadStatic] private static bool _bodyPhysics;
        [System.ThreadStatic] private static bool _nativeAutofill;

        [HarmonyPatch(typeof(FluidManager), nameof(FluidManager.GetLiquid), typeof(int), typeof(int))]
        [HarmonyPostfix]
        private static void ReadBlock(int __0, int __1, ref byte __result)
        {
            if (!WorldLiquidRuntime.TryGetAt(new Vector2Int(__0, __1), out var state)) return;
            if (_nativeAutofill) __result = 0;
            else NativeFluidRuntime.TryGetPoolIndex(state.Definition.Id, out __result);
        }

        [HarmonyPatch(typeof(FluidManager), nameof(FluidManager.GetLiquid), typeof(Vector2))]
        [HarmonyPostfix]
        private static void ReadWorldBlock(Vector2 __0, ref byte __result)
        {
            if (WorldLiquidRuntime.Ready)
            {
                var cell = WorldGeneration.world.WorldToBlockPos(__0);
                ReadBlock(cell.x, cell.y, ref __result);
            }
        }

        [HarmonyPatch(typeof(FluidManager), "SetLiquid", typeof(int), typeof(int), typeof(byte))]
        [HarmonyPrefix]
        private static bool SetBlock(int __0, int __1, byte __2) => SetBlock(new Vector2Int(__0, __1), __2);

        [HarmonyPatch(typeof(FluidManager), "SetLiquid", typeof(Vector2), typeof(byte))]
        [HarmonyPrefix]
        private static bool SetWorldBlock(Vector2 __0, byte __1) =>
            !WorldLiquidRuntime.Ready || SetBlock(WorldGeneration.world.WorldToBlockPos(__0), __1);

        private static bool SetBlock(Vector2Int cell, byte index)
        {
            if (!WorldLiquidRuntime.Ready) return true;
            if (!NativeFluidRuntime.TryGetPool(index, out _) && !WorldLiquidRuntime.ContainsCell(cell)) return true;
            NativeFluidRuntime.TryWrite(cell, index, out _);
            return false;
        }

        [HarmonyPatch(typeof(FluidManager), nameof(FluidManager.StartFill))]
        [HarmonyPrefix]
        private static bool StartPoolFill(Vector2Int __0, byte __1, int __2)
        {
            if (!NativeFluidRuntime.TryGetPool(__1, out var pool)) return true;
            pool.FloodFill(__0, __2);
            return false;
        }

        [HarmonyPatch(typeof(FluidManager), nameof(FluidManager.Swap))]
        [HarmonyPrefix]
        private static bool RestrictPoolSwaps(FluidManager __instance, Vector2Int __0, Vector2Int __1) =>
            __instance != FluidManager.main ||
            WorldLiquidRuntime.AllowsFluidSwap(__0) && WorldLiquidRuntime.AllowsFluidSwap(__1);

        [HarmonyPatch(typeof(FluidManager), nameof(FluidManager.Clear))]
        [HarmonyPostfix]
        private static void PutBackPoolMarkers() => NativeFluidRuntime.RestoreMirrors();

        [HarmonyPatch(typeof(WaterContainerItem), "Update")]
        [HarmonyPrefix]
        private static void ReadStockAutofill(out bool __state)
        {
            __state = _nativeAutofill;
            // The stock refill consumes a whole native block. SLA pools meter their volume in Fill.
            _nativeAutofill = true;
        }

        [HarmonyPatch(typeof(WaterContainerItem), "Update")]
        [HarmonyFinalizer]
        private static void EndStockAutofill(bool __state) => _nativeAutofill = __state;

        [HarmonyPatch(typeof(FluidManager), nameof(FluidManager.WaterInfo))]
        [HarmonyPrefix]
        [HarmonyBefore(CclContentBackend.PluginGuid)]
        [HarmonyPriority(Priority.First)]
        private static bool ReadPhysics(Vector2Int __0, ref (float buoyancy, float drag, int type) __result)
        {
            if (!WorldLiquidRuntime.TryGetAt(__0, out var state)) return true;
            var options = state.Definition.Options;
            // A positive type activates native swimming without a built-in liquid's special-case effects.
            __result = _bodyPhysics && !options.PushBodies ? (0f, 1f, 8) : (options.Buoyancy, options.Drag, 8);
            return false;
        }

        [HarmonyPatch(typeof(FluidManager), nameof(FluidManager.LiquidColor))]
        [HarmonyPrefix]
        [HarmonyBefore(CclContentBackend.PluginGuid)]
        private static bool ReadColor(Vector2Int __0, ref Color __result)
        {
            if (!WorldLiquidRuntime.TryGetAt(__0, out var state)) return true;
            __result = WorldLiquidRuntime.ColorOf(state.Definition);
            return false;
        }

        [HarmonyPatch(typeof(FluidManager), nameof(FluidManager.LiquidName))]
        [HarmonyPrefix]
        [HarmonyBefore(CclContentBackend.PluginGuid)]
        private static bool ReadName(Vector2Int __0, ref (string, string) __result)
        {
            if (!WorldLiquidRuntime.TryGetAt(__0, out var state)) return true;
            var options = state.Definition.Options;
            string name = state.Definition.LiquidId, description = "";
            if (Liquids.Registry.TryGetValue(name, out var liquid) && !string.IsNullOrEmpty(liquid.localeName))
            {
                name = Locale.GetOther(liquid.localeName);
                description = Locale.GetOther(liquid.localeName + "dsc");
            }
            __result = (options.Name ?? name, options.Description ?? description);
            return false;
        }

        [HarmonyPatch(typeof(FluidManager), nameof(FluidManager.HasLiquid))]
        [HarmonyPrefix]
        private static bool HasLiquid(Vector2Int __0, ref bool __result)
        {
            if (!WorldLiquidRuntime.TryGetAt(__0, out _)) return true;
            __result = true;
            return false;
        }

        [HarmonyPatch(typeof(FluidManager), nameof(FluidManager.Empty), typeof(Vector2Int))]
        [HarmonyPrefix]
        private static bool Empty(Vector2Int __0, ref bool __result)
        {
            if (!WorldLiquidRuntime.TryGetAt(__0, out _)) return true;
            __result = false;
            return false;
        }

        [HarmonyPatch(typeof(FluidManager), nameof(FluidManager.DrinkLiquid))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        [HarmonyBefore(CclContentBackend.PluginGuid)]
        private static bool Drink(Vector2Int __0, Body __1)
        {
            if (!WorldLiquidRuntime.TryGetAt(__0, out var state)) return true;
            if (WorldLiquidRuntime.Authority) WorldLiquids.TryDrink(__0, __1, state.Definition.Options.DrinkAmount);
            else if (state.Definition.Options.Drink && __1 == PlayerCamera.main?.body) TogetherWorldLiquids.RequestDrink(__0, __1);
            return false;
        }

        [HarmonyPatch(typeof(WaterContainerItem), "Update")]
        [HarmonyPostfix]
        private static void Fill(WaterContainerItem __instance)
        {
            if (!WorldLiquidRuntime.Ready || !WorldLiquidRuntime.Authority || !__instance.AutoFill || __instance.SpaceLeft <= 0f) return;
            var parent = __instance.transform.parent;
            if (parent && parent.GetComponent<Container>()) return;
            var cell = WorldGeneration.world.WorldToBlockPos(__instance.transform.position);
            if (WorldLiquidRuntime.TryGetAt(cell, out var state))
                WorldLiquids.TryFill(cell, __instance, state.Definition.Options.FillAmount);
        }

        [HarmonyPatch(typeof(LiquidAffect), "FixedUpdate")]
        [HarmonyPrefix]
        private static void MeasureWetness(Body ___body, Limb ___limb, out (bool BodyPhysics, float? Wetness) __state)
        {
            __state = (_bodyPhysics, null);
            _bodyPhysics = ___body || ___limb;
            if (___body && WorldLiquidRuntime.Ready &&
                WorldLiquidRuntime.TryGetAt(WorldGeneration.world.WorldToBlockPos(___body.transform.position), out _))
                __state.Wetness = ___body.wetness;
        }

        [HarmonyPatch(typeof(LiquidAffect), "FixedUpdate")]
        [HarmonyFinalizer]
        private static void RestoreWetness(Body ___body, (bool BodyPhysics, float? Wetness) __state)
        {
            // The pool applies its configured exposure separately to the owning player.
            _bodyPhysics = __state.BodyPhysics;
            if (__state.Wetness.HasValue && ___body) ___body.wetness = __state.Wetness.Value;
        }
    }

    [HarmonyPatch]
    internal static class WorldLiquidNativeGridScope
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(FluidManager), nameof(FluidManager.SimulationStep));
            yield return AccessTools.DeclaredMethod(typeof(FluidManager), nameof(FluidManager.RenderFluids));
        }

        // SLA pools use their own surface instead of the native particle buffers.
        [HarmonyPriority(Priority.First)]
        private static void Prefix(MethodBase __originalMethod, out bool __state)
        {
            __state = __originalMethod.Name == nameof(FluidManager.RenderFluids);
            if (__state) NativeFluidRuntime.HideMirrors();
        }

        [HarmonyPriority(Priority.Last)]
        private static void Finalizer(bool __state)
        {
            if (__state) NativeFluidRuntime.ShowMirrors();
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            if (original.Name != nameof(FluidManager.SimulationStep)) return instructions;
            var code = new List<CodeInstruction>(instructions);
            // Only the source-cell test changes. Empty still sees occupied pool cells.
            int source = code.FindIndex(instruction => instruction.opcode == OpCodes.Call &&
                instruction.operand is MethodInfo method && method.DeclaringType == typeof(byte[,]) && method.Name == "Get");
            if (source < 0) throw new InvalidOperationException("The native fluid source-cell read was not found.");
            code[source].operand = AccessTools.DeclaredMethod(typeof(NativeFluidRuntime), nameof(NativeFluidRuntime.ReadSimulationCell));
            return code;
        }
    }

    [HarmonyPatch(typeof(FluidManager), "HasWetLiquid")]
    internal static class WorldLiquidWetPatch
    {
        [HarmonyPrepare]
        private static bool Prepare() => AccessTools.DeclaredMethod(typeof(FluidManager), "HasWetLiquid") != null;

        [HarmonyPrefix]
        private static bool Prefix(Vector2Int __0, ref bool __result)
        {
            if (!WorldLiquidRuntime.TryGetAt(__0, out var state)) return true;
            __result = state.Definition.Options.Wet;
            return false;
        }
    }
}
