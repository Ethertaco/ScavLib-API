using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ScavLib.compat.ccl;
using ScavLib.item;
using ScavLib.item.patches;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ScavLib.save.patches
{
    /// <summary>Restores SLA values on the item made for each native save record.</summary>
    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.TryLoadGame))]
    [HarmonyAfter(CclContentBackend.PluginGuid)]
    internal static class NativeItemLoadPatch
    {
        [HarmonyPrefix]
        private static void Prefix(out ModSave.LoadFrame __state) => __state = ModSave.BeginLoad();

        [HarmonyFinalizer]
        private static void Finalizer(ModSave.LoadFrame __state, Exception __exception) => __state?.End(__exception == null);

        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            int recordLocal = original.GetMethodBody().LocalVariables.Single(local => local.LocalType == typeof(SavedItem)).LocalIndex;
            var decode = AccessTools.DeclaredMethod(typeof(JToken), nameof(JToken.ToObject), Type.EmptyTypes, new[] { typeof(SavedItem[]) });
            var getItem = AccessTools.DeclaredMethod(typeof(GameObject), nameof(GameObject.GetComponent), Type.EmptyTypes, new[] { typeof(Item) });
            var instantiate = AccessTools.DeclaredMethod(typeof(Object), nameof(Object.Instantiate),
                new[] { typeof(Object), typeof(Vector3), typeof(Quaternion) });
            var read = AccessTools.DeclaredMethod(typeof(ItemSaveSection), nameof(ItemSaveSection.Read));
            var restore = AccessTools.DeclaredMethod(typeof(NativeItemLoadPatch), nameof(RestoreItem));
            var create = AccessTools.DeclaredMethod(typeof(NativeItemLoadPatch), nameof(SpawnSavedItem));
            bool standalone = !CclContentBackend.Selected;
            int reads = 0, restores = 0, factories = 0;
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(decode))
                {
                    reads++;
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = read;
                }
                else if (instruction.Calls(getItem))
                {
                    restores++;
                    yield return new CodeInstruction(OpCodes.Ldloc, (short)recordLocal).MoveLabelsFrom(instruction).MoveBlocksFrom(instruction);
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = restore;
                }
                else if (standalone && instruction.Calls(instantiate))
                {
                    factories++;
                    yield return new CodeInstruction(OpCodes.Ldloc, (short)recordLocal).MoveLabelsFrom(instruction).MoveBlocksFrom(instruction);
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = create;
                }
                yield return instruction;
            }
            if (reads != 1 || restores != 1 || (standalone && factories != 1))
                throw new InvalidOperationException("The game's load method no longer has the expected item restore calls.");
        }

        private static Object SpawnSavedItem(Object prefab, Vector3 position, Quaternion rotation, SavedItem record)
        {
            if (CustomItemRegistry.TryGet(record.id, out var item) &&
                UtilsCreatePatch.TrySpawnAt(record.id, item, position, rotation, out var result))
                return result;
            return Object.Instantiate(prefab, position, rotation);
        }

        private static Item RestoreItem(GameObject gameObject, SavedItem record)
        {
            var item = gameObject.GetComponent<Item>();
            ItemSaveSection.Restore(item, record);
            return item;
        }
    }
}
