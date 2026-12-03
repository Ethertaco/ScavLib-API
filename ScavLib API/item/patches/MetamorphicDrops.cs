using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace ScavLib.item.patches
{
    [HarmonyPatch]
    internal static class MetamorphicDrops
    {
        private static readonly MethodInfo NativeDraw = typeof(Item).GetMethod("GetRandomItem", BindingFlags.Public | BindingFlags.Static);
        private static readonly FieldInfo Secret = typeof(ItemInfo).GetField("secret");
        private static bool Prepare() => TargetMethod() != null && NativeDraw != null;
        private static MethodBase TargetMethod() => typeof(Item).Assembly.GetType("CrystalMetamorphic")?.GetMethod("Touched");

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var validate = AccessTools.DeclaredMethod(typeof(MetamorphicDrops), nameof(RespectExclusion));
            foreach (var instruction in instructions)
            {
                yield return instruction;
                // Keep the native call so compatible loaders can apply their own loot rules.
                if (instruction.Calls(NativeDraw)) yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Call, validate);
            }
        }

        private static string RespectExclusion(string selected)
        {
            if (!CustomItemRegistry.TryGet(selected, out var choice) || choice.MetamorphicDrop != false)
                return selected;

            var eligible = Item.GlobalItems.Where(entry => entry.Value != null && !(Secret?.GetValue(entry.Value) is true) &&
                ItemEconomy.CanTrade(entry.Value) && (!CustomItemRegistry.TryGet(entry.Key, out var custom) ||
                    custom.MetamorphicDrop != false)).Select(entry => entry.Key).ToList();
            return eligible.Count == 0 ? selected : eligible[UnityEngine.Random.Range(0, eligible.Count)];
        }
    }
}
