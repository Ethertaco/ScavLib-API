using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine.Rendering.Universal;

namespace ScavLib.item.patches
{
    /// <summary>Lets a flashlight registered through SLA use the native per-frame lighting behavior.</summary>
    [HarmonyPatch(typeof(CustomItemBehaviour), "Update")]
    internal static class NativeFlashlightPatch
    {
        internal static bool IsCustomFlashlight(Item item) => item != null &&
            CustomItemRegistry.TryGetRuntime(item.id, out var custom) && custom.TemplateId == "flashlight";

        private static string BehaviorId(Item item) => IsCustomFlashlight(item) ? "flashlight" : item.id;

        private static void SetIntensity(Light2D light, float value)
        {
            var parent = light.transform.parent;
            if (parent && parent.TryGetComponent<Item>(out var item) && CustomItemRegistry.TryGetRuntime(item.id, out var custom) &&
                custom.Advanced?.Light?.Intensity is float intensity) value *= intensity;
            light.intensity = value;
        }

        [HarmonyTranspiler]
        internal static IEnumerable<CodeInstruction> MapBehaviorId(IEnumerable<CodeInstruction> instructions)
        {
            var id = AccessTools.Field(typeof(Item), nameof(Item.id));
            var resolve = AccessTools.Method(typeof(NativeFlashlightPatch), nameof(BehaviorId));
            var intensity = AccessTools.PropertySetter(typeof(Light2D), nameof(Light2D.intensity));
            var setIntensity = AccessTools.Method(typeof(NativeFlashlightPatch), nameof(SetIntensity));
            bool replaced = false;
            foreach (var instruction in instructions)
            {
                // The first ID read selects the behavior. Keep the registered ID for all other game logic.
                if (!replaced && instruction.opcode == OpCodes.Ldfld && Equals(instruction.operand, id))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = resolve;
                    replaced = true;
                }
                // Together can write the native beam value again when it replays a remote light mode.
                else if (instruction.Calls(intensity))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = setIntensity;
                }
                yield return instruction;
            }
            if (!replaced)
                throw new InvalidOperationException("The native behavior no longer reads Item.id.");
        }

        internal static void AllowTogetherLightState(Item item, ref bool __result)
        {
            if (!__result && IsCustomFlashlight(item))
                __result = true;
        }
    }
}
