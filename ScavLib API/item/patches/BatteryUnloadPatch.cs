using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using ScavLib.compat.ccl;
using UnityEngine;

namespace ScavLib.item.patches
{
    /// <summary>Recreates an unloaded battery through the backend that registered it.</summary>
    [HarmonyPatch(typeof(BatteryItem), nameof(BatteryItem.UnloadBattery))]
    internal static class BatteryUnloadPatch
    {
        [HarmonyTranspiler]
        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            bool LoadsResource(CodeInstruction instruction) =>
                IsCallTo(instruction, typeof(Resources), nameof(Resources.Load), 1);
            bool InstantiatesObject(CodeInstruction instruction) =>
                IsCallTo(instruction, typeof(UnityEngine.Object), nameof(UnityEngine.Object.Instantiate), 3);
            int loadIndex = code.FindIndex(LoadsResource);
            int createIndex = code.FindIndex(InstantiatesObject);
            if (loadIndex < 0 || createIndex <= loadIndex || code.FindLastIndex(LoadsResource) != loadIndex ||
                code.FindLastIndex(InstantiatesObject) != createIndex)
                throw new InvalidOperationException("The battery unload method no longer contains one resource creation sequence.");

            // Leave the battery ID on the stack and route its instantiation as one operation.
            code[loadIndex].opcode = OpCodes.Nop;
            code[loadIndex].operand = null;
            code[createIndex].operand = AccessTools.Method(typeof(BatteryUnloadPatch), nameof(InstantiateBattery));
            return code;
        }

        private static bool IsCallTo(CodeInstruction instruction, Type type, string name, int parameters) =>
            instruction.opcode == OpCodes.Call && instruction.operand is MethodInfo method && !method.IsGenericMethod &&
            method.DeclaringType == type && method.Name == name && method.GetParameters().Length == parameters;

        private static UnityEngine.Object InstantiateBattery(string id, Vector3 position, Quaternion rotation)
        {
            if (CclContentBackend.TryGetBatteryTemplate(id, out _))
                return CclContentBackend.InstantiateBattery(id, position, rotation) ??
                    throw new InvalidOperationException($"Could not unload the registered battery '{id}'.");
            if (CustomItemRegistry.TryGetRuntime(id, out var custom) && custom.Info is BatteryInfo)
            {
                if (UtilsCreatePatch.TrySpawnAt(id, custom, position, rotation, out var result) && result != null)
                    return result;
                throw new InvalidOperationException($"Could not unload the registered battery '{id}'.");
            }
            return UnityEngine.Object.Instantiate(Resources.Load(id), position, rotation);
        }
    }
}
