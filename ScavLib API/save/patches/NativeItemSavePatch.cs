using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using Newtonsoft.Json;
using UnityEngine;

namespace ScavLib.save.patches
{
    /// <summary>Captures the game's item order and writes SLA values in the same save operation.</summary>
    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.SaveGame))]
    internal static class NativeItemSavePatch
    {
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var getComponents = AccessTools.DeclaredMethod(typeof(GameObject), nameof(GameObject.GetComponents),
                Type.EmptyTypes, new[] { typeof(Component) });
            var serialize = AccessTools.DeclaredMethod(typeof(JsonConvert), nameof(JsonConvert.SerializeObject),
                new[] { typeof(object), typeof(Formatting), typeof(JsonSerializerSettings) });
            var capture = AccessTools.DeclaredMethod(typeof(NativeItemSavePatch), nameof(CaptureItem));
            var write = AccessTools.DeclaredMethod(typeof(ItemSaveSection), nameof(ItemSaveSection.Write));

            // Together may invoke several saves for different bodies. Each native call gets its own list.
            var items = generator.DeclareLocal(typeof(List<Item>));
            yield return new CodeInstruction(OpCodes.Newobj, AccessTools.Constructor(typeof(List<Item>), Type.EmptyTypes));
            yield return new CodeInstruction(OpCodes.Stloc, items);

            int captures = 0;
            int writes = 0;
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(getComponents))
                {
                    captures++;
                    yield return new CodeInstruction(OpCodes.Ldloc, items).MoveLabelsFrom(instruction).MoveBlocksFrom(instruction);
                    yield return new CodeInstruction(OpCodes.Call, capture);
                }
                else if (instruction.Calls(serialize))
                {
                    writes++;
                    yield return new CodeInstruction(OpCodes.Ldloc, items).MoveLabelsFrom(instruction).MoveBlocksFrom(instruction);
                    yield return new CodeInstruction(OpCodes.Call, write);
                }
                else
                {
                    yield return instruction;
                }
            }
            if (captures == 0 || writes != 1)
                throw new InvalidOperationException("The game's save method no longer has the expected item and serialization calls.");
        }

        private static Component[] CaptureItem(GameObject gameObject, List<Item> items)
        {
            if (gameObject.TryGetComponent<Item>(out var item))
                items.Add(item);
            return gameObject.GetComponents<Component>();
        }
    }
}
