using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using ScavLib.compat.ccl;
using ScavLib.event_bus.events;
using UnityEngine;

namespace ScavLib.event_bus.patches
{
    /// <summary>Collects real outputs inside the result generator, then publishes after the craft completes.</summary>
    internal sealed class CraftObservation
    {
        [ThreadStatic] private static CraftObservation _active;

        private readonly CraftObservation _previous;
        private readonly Recipe _recipe;
        private readonly List<Item> _items = new List<Item>();
        private Body _actor;
        private bool _inResult;
        private float _liquid;

        private CraftObservation(Recipe recipe, Body actor)
        {
            _previous = _active;
            _recipe = recipe;
            _actor = actor;
        }

        internal static CraftObservation Begin(Recipe recipe, Body actor)
        {
            if (recipe?.result == null || !EventBus.IsObserved<RecipeCraftedEvent>()) return null;
            return _active = new CraftObservation(recipe, actor);
        }

        internal static CraftObservation EnterResult(RecipeResult result, Body actor, out bool previous)
        {
            var frame = _active;
            previous = false;
            if (frame == null || !ReferenceEquals(frame._recipe.result, result)) return null;
            previous = frame._inResult;
            frame._inResult = true;
            frame._actor = actor;
            return frame;
        }

        internal void LeaveResult(bool previous) => _inResult = previous;

        internal static void Spawned(GameObject result)
        {
            var frame = _active;
            if (frame == null || !frame._inResult || frame._recipe.result.isLiquid || !result ||
                !result.TryGetComponent<Item>(out var item) || item.id != frame._recipe.result.id ||
                frame._items.Contains(item)) return;
            frame._items.Add(item);
        }

        internal static void Filled(WaterContainerItem container, string liquidId, float amount)
        {
            var frame = _active;
            if (frame == null || !frame._inResult || !frame._recipe.result.isLiquid ||
                frame._recipe.result.id != liquidId || !(amount > 0f)) return;
            frame._liquid += amount;
            var item = container.GetComponent<Item>();
            if (item && !frame._items.Contains(item)) frame._items.Add(item);
        }

        internal void Finish(bool accepted)
        {
            _active = _previous;
            if (!accepted || !_actor || (_items.Count == 0 && _liquid <= 0f)) return;
            EventBus.Post(new RecipeCraftedEvent(_actor, _recipe, _items.ToArray(), _liquid));
        }
    }

    [HarmonyPatch]
    internal static class CraftEventPatches
    {
        [HarmonyPatch(typeof(Recipe), nameof(Recipe.TryMake))]
        [HarmonyPrefix]
        private static void BeginCraft(Recipe __instance, out CraftObservation __state) =>
            __state = CraftObservation.Begin(__instance, PlayerCamera.main?.body);

        [HarmonyPatch(typeof(Recipe), nameof(Recipe.TryMake))]
        [HarmonyFinalizer]
        private static void EndCraft(CraftObservation __state, Exception __exception) => __state?.Finish(__exception == null);

        [HarmonyPatch(typeof(RecipeResult), nameof(RecipeResult.SpawnResult))]
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static void EnterResult(RecipeResult __instance, out (CraftObservation Frame, bool Previous) __state)
        {
            var frame = CraftObservation.EnterResult(__instance, PlayerCamera.main?.body, out bool previous);
            __state = (frame, previous);
        }

        [HarmonyPatch(typeof(RecipeResult), nameof(RecipeResult.SpawnResult))]
        [HarmonyFinalizer]
        private static void LeaveResult((CraftObservation Frame, bool Previous) __state) =>
            __state.Frame?.LeaveResult(__state.Previous);

        [HarmonyPatch(typeof(WaterContainerItem), nameof(WaterContainerItem.AddLiquid))]
        [HarmonyPostfix]
        private static void ObserveLiquid(WaterContainerItem __instance, string liquidId, float __result) =>
            CraftObservation.Filled(__instance, liquidId, __result);
    }

    [HarmonyPatch]
    internal static class CraftResultSpawnPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(Utils), nameof(Utils.Create),
                new[] { typeof(string), typeof(Vector2), typeof(float) });

            // CCL may create its own recipe products without going through Utils.Create.
            var instantiate = CclContentBackend.ApiAssembly?.GetType("CUCoreLib.Helpers.CustomInstantiate");
            if (instantiate != null && AccessTools.DeclaredMethod(instantiate, "InstantiateReturn",
                    new[] { typeof(string), typeof(Vector3), typeof(Quaternion), typeof(float?) }) is MethodInfo cclCreate)
                yield return cclCreate;
        }

        [HarmonyPostfix]
        private static void Postfix(GameObject __result) => CraftObservation.Spawned(__result);
    }
}
