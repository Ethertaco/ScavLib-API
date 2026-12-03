using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using ScavLib.compat.ccl;

namespace ScavLib.liquid
{
    internal static class ContainerLiquidPatches
    {
        private sealed class MedicalEffects
        {
            internal LiquidType.OnHealthUse Apply;
            internal LiquidType.OnHealthUse Inject;
        }

        private static readonly ConditionalWeakTable<LiquidType, MedicalEffects> Effects =
            new ConditionalWeakTable<LiquidType, MedicalEffects>();
        private static readonly ConditionalWeakTable<LiquidType, RoomUse> RoomEffects =
            new ConditionalWeakTable<LiquidType, RoomUse>();
        private static readonly Dictionary<string, RoomUse> RoomLiquids = new Dictionary<string, RoomUse>();
        private static readonly FieldInfo DrinkUse = AccessTools.Field(typeof(LiquidType), nameof(LiquidType.onDrink));
        private static readonly FieldInfo HealthUse = AccessTools.Field(typeof(LiquidType), nameof(LiquidType.onHealthUse));
        private static readonly FieldInfo Registry = AccessTools.Field(typeof(Liquids), nameof(Liquids.Registry));
        private static readonly MethodInfo CanPicker = AccessTools.DeclaredMethod(typeof(CustomLiquidRegistry), nameof(CustomLiquidRegistry.PickCan));
        private static readonly MethodInfo BarrelPicker = AccessTools.DeclaredMethod(typeof(CustomLiquidRegistry), nameof(CustomLiquidRegistry.PickBarrel));
        private static readonly MethodInfo RegistryCount = AccessTools.PropertyGetter(typeof(Dictionary<string, LiquidType>), "Count");
        private static readonly MethodInfo RandomRange = AccessTools.DeclaredMethod(typeof(UnityEngine.Random), nameof(UnityEngine.Random.Range),
            new[] { typeof(int), typeof(int) });

        internal static bool CanPublish(bool includeInCans, bool includeInBarrels, LiquidType.OnHealthUse apply,
            LiquidType.OnHealthUse inject, out string path)
        {
            path = null;
            if (!includeInCans && !IsApplied(nameof(CanRandomLiquidPatch))) path = "includeInRandomCans";
            else if (!includeInBarrels && !CclContentBackend.Selected && !IsApplied(nameof(BarrelRandomLiquidPatch)))
                path = "includeInMiniBarrels";
            else if (!CclContentBackend.Selected && apply != null && !IsApplied(nameof(TopicalLiquidPatch)))
                path = "onApplyToLimb";
            else if (!CclContentBackend.Selected && inject != null && !IsApplied(nameof(InjectedLiquidPatch)))
                path = "onInject";
            return path == null;
        }

        private static bool IsApplied(string name) => ScavLibPlugin.PatchStatus.TryGetValue(name, out bool applied) && applied;

        internal static void SetMedicalEffects(LiquidType type, LiquidType.OnHealthUse apply, LiquidType.OnHealthUse inject)
        {
            Effects.Remove(type);
            if (apply != null || inject != null)
                Effects.Add(type, new MedicalEffects { Apply = apply, Inject = inject });
        }

        internal static Action InstallRoomEffects(string id, string owner, LiquidType installed, LiquidUseProfile profile)
        {
            if (profile == null || !profile.HasEffects) return null;
            var entry = new RoomUse(owner, installed, profile);
            RoomLiquids.Add(id, entry);
            entry.Rebind(id);
            return () =>
            {
                entry.Detach();
                RoomLiquids.Remove(id);
            };
        }

        internal static void RefreshRoomEffects()
        {
            foreach (var entry in RoomLiquids) entry.Value.Rebind(entry.Key);
        }

        private static LiquidType.OnDrink ResolveDrink(LiquidType liquid) =>
            (RoomEffects.TryGetValue(liquid, out var room) ? room.Drink : null) ?? liquid.onDrink;

        private static LiquidType.OnHealthUse ResolveTopical(LiquidType liquid) =>
            (RoomEffects.TryGetValue(liquid, out var room) ? room.Apply : null) ??
            (Effects.TryGetValue(liquid, out var effects) ? effects.Apply : null) ?? liquid.onHealthUse;

        private static LiquidType.OnHealthUse ResolveInjection(LiquidType liquid) =>
            (RoomEffects.TryGetValue(liquid, out var room) ? room.Inject : null) ??
            (Effects.TryGetValue(liquid, out var effects) ? effects.Inject : null) ?? liquid.onHealthUse;

        private static IEnumerable<CodeInstruction> RouteUse(IEnumerable<CodeInstruction> instructions, FieldInfo callback, string resolver)
        {
            var code = instructions.ToList();
            // Preserve the original mixture, dose, target checks and side effects around the delegate call.
            var load = code.Single(instruction => instruction.LoadsField(callback));
            load.opcode = OpCodes.Call;
            load.operand = AccessTools.DeclaredMethod(typeof(ContainerLiquidPatches), resolver);
            return code;
        }

        [HarmonyPatch(typeof(WaterContainerItem), nameof(WaterContainerItem.Drink))]
        internal static class DrinkLiquidPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
                RouteUse(instructions, DrinkUse, nameof(ResolveDrink));
        }

        [HarmonyPatch(typeof(WaterContainerItem), nameof(WaterContainerItem.ApplyToLimb))]
        internal static class TopicalLiquidPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
                RouteUse(instructions, HealthUse, nameof(ResolveTopical));
        }

        [HarmonyPatch(typeof(WaterContainerItem), nameof(WaterContainerItem.Inject))]
        internal static class InjectedLiquidPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
                RouteUse(instructions, HealthUse, nameof(ResolveInjection));
        }

        private sealed class RoomUse
        {
            private readonly LiquidType _installed;
            private LiquidType _bound;
            internal readonly LiquidType.OnDrink Drink;
            internal readonly LiquidType.OnHealthUse Apply, Inject;

            internal RoomUse(string owner, LiquidType installed, LiquidUseProfile profile)
            {
                _installed = installed;
                Drink = profile.DrinkHandler(owner);
                Apply = LiquidUseProfile.Treatment(owner, profile.Apply ?? profile.Health);
                Inject = LiquidUseProfile.Treatment(owner, profile.Inject ?? profile.Health);
            }

            internal void Rebind(string id)
            {
                Liquids.Registry.TryGetValue(id, out var type);
                if (ReferenceEquals(type, _bound)) return;
                Detach();
                // CCL may replay its room snapshot and replace the native liquid object after SLA has received its data.
                if (type == null || (!ReferenceEquals(type, _installed) && !CclContentBackend.IsSnapshotLiquid(id))) return;
                RoomEffects.Add(type, this);
                _bound = type;
            }

            internal void Detach()
            {
                if (_bound == null) return;
                RoomEffects.Remove(_bound);
                _bound = null;
            }
        }

        [HarmonyPatch(typeof(NonDescriptCan), "Start")]
        internal static class CanRandomLiquidPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var code = instructions.ToList();
                var pick = code.Single(instruction => instruction.operand is MethodInfo method && method.DeclaringType == typeof(Utils) &&
                    method.Name == nameof(Utils.PickRandom) && method.ReturnType == typeof(KeyValuePair<string, LiquidType>));
                pick.operand = CanPicker;
                return code;
            }
        }

        [HarmonyPatch(typeof(WorldGeneration), "DistributeMiniBarrels")]
        internal static class BarrelRandomLiquidPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                var code = instructions.ToList();
                int pick = code.FindIndex(instruction => instruction.operand is MethodInfo method &&
                    method.DeclaringType == typeof(Enumerable) && method.Name == nameof(Enumerable.ElementAt) &&
                    method.ReturnType == typeof(KeyValuePair<string, LiquidType>));
                // Replace the single registry draw and its index calculation. Leave barrel generation intact.
                if (pick < 5 || !code[pick - 5].LoadsField(Registry) || code[pick - 4].opcode != OpCodes.Ldc_I4_0 ||
                    !code[pick - 3].LoadsField(Registry) || !code[pick - 2].Calls(RegistryCount) || !code[pick - 1].Calls(RandomRange) ||
                    code.GetRange(pick - 4, 5).Any(instruction => instruction.labels.Count != 0 || instruction.blocks.Count != 0))
                    throw new InvalidOperationException("Could not locate the native mini-barrel liquid draw.");
                code[pick - 4].opcode = OpCodes.Call;
                code[pick - 4].operand = BarrelPicker;
                code.RemoveRange(pick - 3, 4);
                return code;
            }
        }
    }
}
