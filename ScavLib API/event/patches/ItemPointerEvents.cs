using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using ScavLib.event_bus.events;
using UnityEngine;
using UnityEngine.EventSystems;

namespace ScavLib.event_bus.patches
{
    [HarmonyPatch]
    internal static class ItemPointerEvents
    {
        private static Item _worldItem;
        private static Item _lastItem;
        private static Item _hoveredItem;
        private static int _hoverFrame = -2;
        private static PlayerCamera _camera;
        private static bool _reportedDrop;

        internal static bool TryGetHovered(out Item item)
        {
            item = _camera && _camera == PlayerCamera.main && Time.frameCount - _hoverFrame <= 1 && _hoveredItem ? _hoveredItem : null;
            return item != null;
        }

        [HarmonyPatch(typeof(PlayerCamera), "HandleMouseOver")]
        [HarmonyPrefix]
        private static void ResetWorldHover() => _worldItem = null;

        [HarmonyPatch(typeof(PlayerCamera), "HandleItemHover")]
        [HarmonyPostfix]
        private static void ObserveWorldItem(Item item) => _worldItem = item;

        [HarmonyPatch(typeof(PlayerCamera), "HandleWhileDragging")]
        [HarmonyPostfix]
        private static void ObservePointer(PlayerCamera __instance, List<RaycastResult> uiCasts)
        {
            if (__instance != PlayerCamera.main) return;
            if (_camera != __instance)
            {
                _camera = __instance;
                _lastItem = null;
            }
            Item inventory = InventoryItem(uiCasts);
            _hoveredItem = inventory ? inventory : _worldItem;
            _hoverFrame = Time.frameCount;
            if (!EventBus.IsObserved<ItemHoveredEvent>())
            {
                _lastItem = null;
                return;
            }

            Item current = _hoveredItem;
            if (current == _lastItem) return;
            _lastItem = current;
            if (current) EventBus.Post(new ItemHoveredEvent(__instance.body, current, inventory != null));
        }

        private static Item InventoryItem(List<RaycastResult> hits)
        {
            foreach (var hit in hits)
            {
                if (!hit.gameObject) continue;
                if (hit.gameObject.TryGetComponent<InvButton>(out var button) && button.Overlaps(hits))
                    return button.GetItem();
                if (hit.gameObject.TryGetComponent<ItemLabel>(out var label)) return label.refItem;
            }
            return null;
        }

        [HarmonyPatch(typeof(PlayerCamera), "HandleReleaseDragging")]
        [HarmonyPrefix]
        private static void BeginRelease(out bool __state)
        {
            __state = _reportedDrop;
            _reportedDrop = false;
        }

        [HarmonyPatch(typeof(PlayerCamera), "HandleReleaseDragging")]
        [HarmonyFinalizer]
        private static void EndRelease(bool __state) => _reportedDrop = __state;

        [HarmonyPatch(typeof(PlayerCamera), "TryPerformInventoryAction")]
        [HarmonyPrefix]
        private static void ObserveRelease(PlayerCamera __instance, RaycastResult hit, List<RaycastResult> uiCasts)
        {
            if (!hit.gameObject) return;
            if (hit.gameObject.TryGetComponent<InvButton>(out var button) && button.Overlaps(uiCasts))
                ReportRelease(__instance, button.GetItem());
            else if (hit.gameObject.TryGetComponent<ItemLabel>(out var label))
                ReportRelease(__instance, label.refItem);
        }

        [HarmonyPatch(typeof(PlayerCamera), "TryPerformWorldActions")]
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> ObserveWorldRelease(IEnumerable<CodeInstruction> instructions)
        {
            var observe = AccessTools.DeclaredMethod(typeof(ItemPointerEvents), nameof(FromWorldHit));
            foreach (var instruction in instructions)
            {
                yield return instruction;
                // Use the collider selected by the original action instead of repeating the pointer query.
                if (instruction.opcode == OpCodes.Call && instruction.operand is MethodInfo method &&
                    method.DeclaringType == typeof(Physics2D) && method.Name == nameof(Physics2D.OverlapPoint) &&
                    method.ReturnType == typeof(Collider2D))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_0);
                    yield return new CodeInstruction(OpCodes.Call, observe);
                }
            }
        }

        private static Collider2D FromWorldHit(Collider2D hit, PlayerCamera camera)
        {
            if (hit && hit.TryGetComponent<Item>(out var target)) ReportRelease(camera, target);
            return hit;
        }

        private static void ReportRelease(PlayerCamera camera, Item target)
        {
            if (_reportedDrop || !EventBus.IsObserved<ItemDroppedOnItemEvent>() || !camera.dragItem ||
                !target || target == camera.dragItem) return;
            _reportedDrop = true;
            EventBus.Post(new ItemDroppedOnItemEvent(camera.body, camera.dragItem, target));
        }
    }
}
