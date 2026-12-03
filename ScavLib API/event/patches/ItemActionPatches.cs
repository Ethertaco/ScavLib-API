using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using ScavLib.event_bus.events;
using UnityEngine;

namespace ScavLib.event_bus.patches
{
    [HarmonyPatch]
    internal static class ItemUseEvents
    {
        [ThreadStatic] private static Item _source;
        [ThreadStatic] private static string _sourceId;

        internal static Item Source => _source;
        internal static string SourceId => _sourceId;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(Body), nameof(Body.UseItem));
            yield return AccessTools.DeclaredMethod(typeof(Body), nameof(Body.UseItemInHand));
        }

        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var invoke = AccessTools.DeclaredMethod(typeof(ItemInfo.Use), "Invoke");
            var use = AccessTools.DeclaredMethod(typeof(ItemUseEvents), nameof(InvokeUse));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(invoke))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = use;
                }
                yield return instruction;
            }
        }

        private static void InvokeUse(ItemInfo.Use action, Body body, Item item)
        {
            var previous = _source;
            string previousId = _sourceId;
            string id = item.id;
            _source = item;
            _sourceId = id;
            try { action(body, item); }
            finally
            {
                _source = previous;
                _sourceId = previousId;
            }
            if (EventBus.IsObserved<ItemUsedEvent>()) EventBus.Post(new ItemUsedEvent(body, item, id));
        }
    }

    [HarmonyPatch]
    internal static class FoodEatenPatch
    {
        private static MethodBase TargetMethod() =>
            AccessTools.DeclaredMethod(typeof(Body), nameof(Body.Eat), new[] { typeof(float), typeof(float), typeof(int) }) ??
            AccessTools.DeclaredMethod(typeof(Body), nameof(Body.Eat), new[] { typeof(float), typeof(float) });

        [HarmonyPrefix]
        private static void Prefix(Body __instance, out float __state) => __state = __instance.hunger;

        [HarmonyPostfix]
        private static void Postfix(Body __instance, object[] __args, bool __runOriginal, float __state)
        {
            if (!__runOriginal || !EventBus.IsObserved<FoodEatenEvent>()) return;
            // The full game rejects food type 2 for character type 2 before applying satiety.
            if (__args.Length == 3 && __instance.charType == 2 && (int)__args[2] == 2) return;
            EventBus.Post(new FoodEatenEvent(__instance, ItemUseEvents.Source, ItemUseEvents.SourceId,
                __instance.hunger - __state));
        }
    }

    [HarmonyPatch]
    internal static class LiquidDrinkEvents
    {
        [ThreadStatic] private static Body _sourceBody;

        private sealed class DrinkSample
        {
            internal Body PreviousBody;
            internal float AmountBefore;
            internal float Thirst;
            internal Item Item;
            internal string Id;
        }

        [HarmonyPatch(typeof(Body), nameof(Body.Drink))]
        [HarmonyPrefix]
        private static void TrackThirst(Body __instance, out float __state) => __state = __instance.thirst;

        [HarmonyPatch(typeof(Body), nameof(Body.Drink))]
        [HarmonyPostfix]
        private static void PostDrink(Body __instance, bool __runOriginal, float __state)
        {
            if (!__runOriginal || _sourceBody == __instance || __instance.thirst == __state ||
                !EventBus.IsObserved<LiquidDrunkEvent>()) return;
            EventBus.Post(new LiquidDrunkEvent(__instance, ItemUseEvents.Source, ItemUseEvents.SourceId, null,
                __instance.thirst - __state));
        }

        [HarmonyPatch(typeof(WaterContainerItem), nameof(WaterContainerItem.Drink))]
        [HarmonyPrefix]
        private static void BeginContainerDrink(WaterContainerItem __instance, Body body, out DrinkSample __state)
        {
            __state = null;
            if (!__instance || !body || !EventBus.IsObserved<LiquidDrunkEvent>()) return;
            var item = __instance.GetComponent<Item>();
            __state = new DrinkSample
            {
                PreviousBody = _sourceBody, AmountBefore = __instance.CurrentTotal, Thirst = body.thirst,
                Item = item, Id = item ? item.id : null
            };
            _sourceBody = body;
        }

        [HarmonyPatch(typeof(WaterContainerItem), nameof(WaterContainerItem.Drink))]
        [HarmonyFinalizer]
        private static void FinishContainerDrink(WaterContainerItem __instance, Body body, DrinkSample __state, Exception __exception)
        {
            if (__state == null) return;
            _sourceBody = __state.PreviousBody;
            if (__exception != null || !__instance) return;
            float volume = __state.AmountBefore - __instance.CurrentTotal;
            if (volume > 0f)
                EventBus.Post(new LiquidDrunkEvent(body, __state.Item, __state.Id, volume, body.thirst - __state.Thirst));
        }

        [HarmonyPatch(typeof(NonDescriptCan), nameof(NonDescriptCan.Eat))]
        [HarmonyPrefix]
        private static void BeginCanDrink(NonDescriptCan __instance, Body body, out DrinkSample __state)
        {
            __state = null;
            if (!body || !EventBus.IsObserved<LiquidDrunkEvent>() ||
                !__instance.TryGetComponent<Item>(out var item)) return;
            __state = new DrinkSample
            {
                PreviousBody = _sourceBody, AmountBefore = item.condition, Thirst = body.thirst, Item = item, Id = item.id
            };
            _sourceBody = body;
        }

        [HarmonyPatch(typeof(NonDescriptCan), nameof(NonDescriptCan.Eat))]
        [HarmonyFinalizer]
        private static void FinishCanDrink(Body body, DrinkSample __state, Exception __exception)
        {
            if (__state == null) return;
            _sourceBody = __state.PreviousBody;
            if (__exception == null && __state.Item && __state.Item.condition < __state.AmountBefore)
                EventBus.Post(new LiquidDrunkEvent(body, __state.Item, __state.Id, null, body.thirst - __state.Thirst));
        }

        [HarmonyPatch(typeof(FluidManager), nameof(FluidManager.DrinkLiquid))]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> RecordWorldDrinks(IEnumerable<CodeInstruction> instructions)
        {
            var invoke = AccessTools.DeclaredMethod(typeof(LiquidType.OnDrink), "Invoke");
            var effect = AccessTools.DeclaredMethod(typeof(LiquidDrinkEvents), nameof(InvokeWorldDrink));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(invoke))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = effect;
                }
                yield return instruction;
            }
        }

        internal static void InvokeWorldDrink(LiquidType.OnDrink effect, float volume, Body body)
        {
            if (!EventBus.IsObserved<LiquidDrunkEvent>() || _sourceBody == body)
            {
                effect(volume, body);
                return;
            }
            var previous = _sourceBody;
            float thirst = body.thirst;
            _sourceBody = body;
            try { effect(volume, body); }
            finally { _sourceBody = previous; }
            EventBus.Post(new LiquidDrunkEvent(body, null, null, volume, body.thirst - thirst));
        }
    }

    [HarmonyPatch]
    internal static class WearableEvents
    {
        [HarmonyPatch(typeof(Body), nameof(Body.WearWearable))]
        [HarmonyPrefix]
        private static void BeforeWear(Body __instance, Item item, out string __state)
        {
            __state = null;
            if (!item || !GameplayObservation.InWorld || !EventBus.IsObserved<WearableEquippedEvent>()) return;
            string slot = item.Stats.wearSlotId;
            if (__instance.GetWearableBySlotID(slot) != item) __state = slot;
        }

        [HarmonyPatch(typeof(Body), nameof(Body.WearWearable))]
        [HarmonyPostfix]
        private static void AfterWear(Body __instance, Item item, string __state)
        {
            if (__state != null && item && __instance.GetWearableBySlotID(__state) == item)
                EventBus.Post(new WearableEquippedEvent(__instance, item, item.id, __state));
        }

        [HarmonyPatch(typeof(Body), nameof(Body.DropWearable))]
        [HarmonyPrefix]
        private static void BeforeRemove(Body __instance, Item item, out string __state)
        {
            __state = null;
            if (!item || !GameplayObservation.InWorld || !EventBus.IsObserved<WearableRemovedEvent>()) return;
            string slot = item.Stats.wearSlotId;
            if (__instance.GetWearableBySlotID(slot) == item) __state = slot;
        }

        [HarmonyPatch(typeof(Body), nameof(Body.DropWearable))]
        [HarmonyPostfix]
        private static void AfterRemove(Body __instance, Item item, string __state)
        {
            if (__state != null && item && __instance.GetWearableBySlotID(__state) != item)
                EventBus.Post(new WearableRemovedEvent(__instance, item, item.id, __state));
        }
    }
}
