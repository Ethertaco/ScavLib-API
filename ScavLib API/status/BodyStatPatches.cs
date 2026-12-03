using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using ScavLib.compat.ccl;
using UnityEngine;

namespace ScavLib.status
{
    internal static class BodyStatPatches
    {
        private static float Adjust(float value, Body body, BodyStat stat)
        {
            if (!StatusRuntime.GetAdjustment(body, stat, out var offset, out var multiplier)) return value;
            double minimum = stat == BodyStat.CarryCapacity ? .01 : 0;
            double maximum = stat == BodyStat.Immunity ? 200 : float.MaxValue;
            return (float)Math.Max(minimum, Math.Min(maximum, (value + offset) * multiplier));
        }

        [HarmonyPatch(typeof(Body), nameof(Body.actualMaxSpeed), MethodType.Getter)]
        internal static class MovementStatPatch
        {
            [HarmonyPriority(Priority.Last)]
            private static void Postfix(Body __instance, ref float __result) =>
                __result = Adjust(__result, __instance, BodyStat.MovementSpeed);
        }

        [HarmonyPatch(typeof(Body), nameof(Body.actualJumpSpeed), MethodType.Getter)]
        internal static class JumpStatPatch
        {
            [HarmonyPriority(Priority.Last)]
            private static void Postfix(Body __instance, ref float __result) =>
                __result = Adjust(__result, __instance, BodyStat.JumpSpeed);
        }

        [HarmonyPatch(typeof(Body), "HandlePeriodicChecks")]
        [HarmonyAfter(CclContentBackend.PluginGuid)]
        internal static class PeriodicStatPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var code = instructions.ToList();
                ReplaceStore(code, nameof(Body.maxEncumberance), nameof(SetCarryCapacity));
                ReplaceStore(code, nameof(Body.totalEncumberance), nameof(SetCarriedWeight));
                ReplaceStore(code, nameof(Body.immunity), nameof(SetImmunity));
                return code;
            }
        }

        [HarmonyPatch(typeof(Body), "HandleBody")]
        [HarmonyAfter(CclContentBackend.PluginGuid)]
        internal static class PainStatPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var code = instructions.ToList();
                ReplaceStore(code, nameof(Body.averagePain), nameof(SetPain));
                return code;
            }
        }

        private static void ReplaceStore(List<CodeInstruction> code, string fieldName, string setter)
        {
            var field = AccessTools.Field(typeof(Body), fieldName);
            var store = code.Last(instruction => instruction.StoresField(field));
            store.opcode = OpCodes.Call;
            store.operand = AccessTools.DeclaredMethod(typeof(BodyStatPatches), setter);
        }

        private static void SetCarryCapacity(Body body, float value) => body.maxEncumberance = Adjust(value, body, BodyStat.CarryCapacity);
        private static void SetCarriedWeight(Body body, float value) => body.totalEncumberance = Adjust(value, body, BodyStat.CarriedWeight);
        private static void SetImmunity(Body body, float value) => body.immunity = Adjust(value, body, BodyStat.Immunity);
        private static void SetPain(Body body, float value) => body.averagePain = Adjust(value, body, BodyStat.AveragePain);

        [HarmonyPatch(typeof(Body), nameof(Body.HandleCirculation))]
        [HarmonyBefore(CclContentBackend.PluginGuid)]
        internal static class CirculationStatPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
            {
                var code = instructions.ToList();
                var step = generator.DeclareLocal(typeof(float));
                InsertTarget(code, step, nameof(Body.respiratoryRate), nameof(Mathf.MoveTowards), BodyStat.RespiratoryRate);
                InsertTarget(code, step, nameof(Body.heartRate), nameof(Mathf.Lerp), BodyStat.HeartRate);
                InsertTarget(code, step, nameof(Body.bloodPressure), nameof(Mathf.Lerp), BodyStat.BloodPressure);
                return code;
            }

            private static void InsertTarget(List<CodeInstruction> code, LocalBuilder step, string fieldName, string methodName, BodyStat stat)
            {
                var field = AccessTools.Field(typeof(Body), fieldName);
                var interpolate = AccessTools.DeclaredMethod(typeof(Mathf), methodName, new[] { typeof(float), typeof(float), typeof(float) });
                int index = code.FindIndex(1, instruction => instruction.StoresField(field));
                while (index >= 1 && !code[index - 1].Calls(interpolate))
                    index = index + 1 < code.Count ? code.FindIndex(index + 1, instruction => instruction.StoresField(field)) : -1;
                if (index < 1) throw new InvalidOperationException($"Could not identify the native interpolation for {fieldName}.");

                // The native stack contains current, target and step. Adjust only the target.
                // Keeping the original call lets CCL apply its own contribution afterward.
                var call = code[index - 1];
                code.InsertRange(index - 1, new[]
                {
                    new CodeInstruction(OpCodes.Stloc, step).MoveLabelsFrom(call).MoveBlocksFrom(call),
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldc_I4, (int)stat),
                    new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(BodyStatPatches), nameof(Adjust))),
                    new CodeInstruction(OpCodes.Ldloc, step)
                });
            }
        }
    }
}
