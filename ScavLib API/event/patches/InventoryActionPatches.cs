using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using ScavLib.event_bus.events;

namespace ScavLib.event_bus.patches
{
    internal static class ItemPossession
    {
        private readonly struct Location
        {
            internal readonly Body Owner;
            internal readonly int Slot;
            internal readonly string WearSlot;
            internal readonly Container Container;

            internal Location(Body owner, int slot, string wearSlot, Container container)
            {
                Owner = owner;
                Slot = slot;
                WearSlot = wearSlot;
                Container = container;
            }
        }

        private sealed class Action
        {
            internal int Depth;
            internal readonly Dictionary<Item, Location> Before = new Dictionary<Item, Location>();
        }

        [ThreadStatic] private static Action _action;
        [ThreadStatic] internal static int RestoreDepth;

        internal static bool Begin(Item item = null)
        {
            if (RestoreDepth != 0) return false;
            if (_action == null)
            {
                if (!GameplayObservation.InWorld ||
                    (!EventBus.IsObserved<ItemPickedUpEvent>() && !EventBus.IsObserved<ItemDroppedEvent>())) return false;
                _action = new Action();
            }
            _action.Depth++;
            if (item && !_action.Before.ContainsKey(item)) _action.Before.Add(item, GetLocation(item));
            return true;
        }

        internal static void End(bool began, Exception error)
        {
            if (!began || --_action.Depth != 0) return;
            var action = _action;
            _action = null;
            if (error != null) return;

            // Resolve the whole action before listeners can modify another affected item.
            var events = new List<BusEvent>();
            foreach (var entry in action.Before)
            {
                var item = entry.Key;
                if (!item) continue;
                var before = entry.Value;
                var after = GetLocation(item);
                if (before.Owner == after.Owner) continue;
                if (before.Owner && EventBus.IsObserved<ItemDroppedEvent>())
                    events.Add(new ItemDroppedEvent(item, before.Slot, before.Owner, before.WearSlot, before.Container));
                if (after.Owner && EventBus.IsObserved<ItemPickedUpEvent>())
                    events.Add(new ItemPickedUpEvent(item, after.Slot, after.Owner, after.WearSlot, after.Container));
            }
            foreach (var value in events) EventBus.Post(value);
        }

        private static Location GetLocation(Item item)
        {
            item.TryGetParentContainer(out var immediate);
            var root = item;
            while (root.TryGetParentContainer(out var parent) && parent.TryGetComponent<Item>(out var enclosing))
                root = enclosing;

            var body = root.GetComponentInParent<Body>();
            if (!body) return default;
            if (body.HoldingItem(root))
                return new Location(body, immediate ? -1 : body.SlotOf(root), null, immediate);
            if (body.HasWearable(root))
                return new Location(body, -1, immediate ? null : root.Stats.wearSlotId, immediate);
            return default;
        }
    }

    [HarmonyPatch]
    internal static class ItemMovementPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(Body), nameof(Body.PickUpItem));
            yield return AccessTools.DeclaredMethod(typeof(Body), nameof(Body.AutoPickUpItem));
            yield return AccessTools.DeclaredMethod(typeof(Body), nameof(Body.DropItem), new[] { typeof(Item) });
            yield return AccessTools.DeclaredMethod(typeof(Body), nameof(Body.WearWearable));
            yield return AccessTools.DeclaredMethod(typeof(Body), nameof(Body.DropWearable));
            yield return AccessTools.DeclaredMethod(typeof(Container), nameof(Container.LoadItem));
            yield return AccessTools.DeclaredMethod(typeof(Container), nameof(Container.UnloadItem));
        }

        [HarmonyPrefix]
        private static void Prefix(Item item, out bool __state) => __state = ItemPossession.Begin(item);

        [HarmonyFinalizer]
        private static void Finalizer(bool __state, Exception __exception) => ItemPossession.End(__state, __exception);
    }

    [HarmonyPatch]
    internal static class InventoryTransactionPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(Body), nameof(Body.SwapSlots));
            yield return AccessTools.DeclaredMethod(typeof(PlayerCamera), "HandleReleaseDragging");
        }

        [HarmonyPrefix]
        private static void Prefix(out bool __state) => __state = ItemPossession.Begin();

        [HarmonyFinalizer]
        private static void Finalizer(bool __state, Exception __exception) => ItemPossession.End(__state, __exception);
    }

    [HarmonyPatch(typeof(SaveSystem), nameof(SaveSystem.TryLoadGame))]
    internal static class RestoreInventoryEventsPatch
    {
        // Together may replace the original load with its own prefix/postfix sequence.
        [HarmonyPrefix, HarmonyPriority(Priority.First)]
        private static void Prefix() => ItemPossession.RestoreDepth++;

        [HarmonyFinalizer, HarmonyPriority(Priority.Last)]
        private static void Finalizer() => ItemPossession.RestoreDepth--;
    }
}
