using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using ScavLib.compat.ccl;
using ScavLib.content;
using HarmonyLib;
using UnityEngine;

namespace ScavLib.item
{
    internal static class ItemAdjustments
    {
        private static readonly Dictionary<string, List<ItemAdjustment>> Entries =
            new Dictionary<string, List<ItemAdjustment>>(StringComparer.Ordinal);
        private static readonly HashSet<(string Item, string Path, string Winner, string Loser)> Reported =
            new HashSet<(string, string, string, string)>();
        private static readonly ConditionalWeakTable<ItemInfo, OriginalFields> Original =
            new ConditionalWeakTable<ItemInfo, OriginalFields>();

        internal static IEnumerable<ItemAdjustment> Get(string itemId) =>
            itemId != null && Entries.TryGetValue(itemId, out var entries) ? entries : Enumerable.Empty<ItemAdjustment>();

        internal static bool TryAdd(ItemAdjustment adjustment)
        {
            if (!Entries.TryGetValue(adjustment.ItemId, out var entries))
                Entries.Add(adjustment.ItemId, entries = new List<ItemAdjustment>());
            if (entries.Any(entry => SameOwner(entry.Owner, adjustment.Owner))) return false;
            entries.Add(adjustment);
            foreach (var conflict in Conflicts(entries))
            {
                string id = adjustment.ItemId;
                if (Reported.Add((id, conflict.Path, conflict.Winner.Owner, conflict.Loser.Owner)))
                    ScavLibPlugin.Log?.LogWarning($"[ItemAdjustments] '{id}' {conflict.Path}: {DescribeConflict(conflict.Path, conflict.Winner, conflict.Loser)}");
            }
            if (CustomItemRegistry.ItemsInitialized && Apply(adjustment.ItemId))
            {
                if (adjustment.Edit != null || adjustment.Fields.Keys.Any(field => field.Name == nameof(ItemInfo.weight) || field.Name == nameof(ItemInfo.scaleWeightWithCondition)))
                    foreach (var item in UnityEngine.Object.FindObjectsOfType<Item>(true))
                        if (item.id == adjustment.ItemId && item.rb) item.rb.mass = item.Stats.weight;
                if (ItemLootPool.pool != null)
                {
                    try { ItemLootPool.InitializePool(); }
                    catch (Exception ex) { ScavLibPlugin.Log?.LogError($"[ItemAdjustments] Loot refresh failed: {ex}"); }
                }
            }
            return true;
        }

        internal static string DescribeConflict(string path, ItemAdjustment winner, ItemAdjustment loser) =>
            $"'{winner.Owner}' (priority {winner.Priority}) supplies '{Convert.ToString(winner.ValueAt(path), CultureInfo.InvariantCulture)}' " +
            $"over '{loser.Owner}' (priority {loser.Priority}).";

        internal static IEnumerable<(string Path, ItemAdjustment Winner, ItemAdjustment Loser)> Conflicts(IEnumerable<ItemAdjustment> entries)
        {
            var byField = Order(entries).SelectMany(entry => entry.Paths.Select(path => (path, entry))).GroupBy(edit => edit.path);
            foreach (var field in byField)
            {
                var winner = field.First().entry;
                foreach (var edit in field.Skip(1))
                    yield return (field.Key, winner, edit.entry);
            }
        }

        internal static bool SameOwner(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        private static IOrderedEnumerable<ItemAdjustment> Order(IEnumerable<ItemAdjustment> entries) =>
            entries.OrderByDescending(entry => entry.Priority).ThenBy(entry => entry.Owner, StringComparer.OrdinalIgnoreCase);

        internal static bool ApplyCatalog()
        {
            bool changed = false;
            foreach (string id in Entries.Keys) changed |= Apply(id);
            return changed;
        }

        internal static bool Apply(string id)
        {
            if (!Entries.TryGetValue(id, out var entries) || Item.GlobalItems == null ||
                !Item.GlobalItems.TryGetValue(id, out var native) || native == null) return false;
            var ordered = Order(entries).Reverse().ToArray();
            ApplyTo(native, ordered, report: true);
            var ccl = CclContentBackend.GetReloadItem(id);
            if (ccl != null && !ReferenceEquals(native, ccl)) ApplyTo(ccl, ordered);
            if (CustomItemRegistry.TryGet(id, out var item) && !ReferenceEquals(native, item.Info) && !ReferenceEquals(ccl, item.Info))
                ApplyTo(item.Info, ordered);
            return true;
        }

        private static void ApplyTo(ItemInfo info, ItemAdjustment[] ordered, bool report = false)
        {
            var original = Original.GetOrCreateValue(info);
            var baseline = CustomItemBuilder.CloneItemInfo(info);
            foreach (var field in original.Fields)
                if (SameValue(field.Key.GetValue(info), field.Value.Published))
                    field.Key.SetValue(baseline, CustomItemBuilder.CopyItemField(field.Value.Before));
            var staged = CustomItemBuilder.CloneItemInfo(baseline);
            foreach (var entry in ordered)
            {
                var candidate = entry.Edit == null ? staged : CustomItemBuilder.CloneItemInfo(staged);
                try
                {
                    ApplyFields(candidate, entry);
                    if (entry.Edit != null)
                    {
                        candidate.SetTags();
                        entry.Edit(candidate);
                        if (candidate.tags == null || candidate.weight != staged.weight && !(candidate.weight > 0f && !float.IsInfinity(candidate.weight)))
                            throw new ArgumentException("Use non-null tags and a finite, positive weight.");
                    }
                    staged = candidate;
                    if (report) entry.Result = ContentRegistrationResult.Registered.ForContent("item-adjustment", entry.ItemId, entry.Owner);
                }
                catch (Exception ex)
                {
                    string message = ex.GetBaseException().Message;
                    if (report) entry.Result = ContentRegistrationResult.Failed("item-adjustment", entry.ItemId, entry.Owner,
                        message, "edit", "ItemEditFailed");
                    ScavLibPlugin.Log?.LogWarning($"[ItemAdjustments] '{entry.Owner}' could not edit '{entry.ItemId}': {message}");
                }
            }

            original.Fields.Clear();
            foreach (var field in info.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (field.IsInitOnly) continue;
                var before = field.GetValue(baseline);
                var after = field.GetValue(staged);
                if (!SameValue(before, after))
                    original.Fields[field] = (before, CustomItemBuilder.CopyItemField(after));
                if (!SameValue(field.GetValue(info), after)) field.SetValue(info, CustomItemBuilder.CopyItemField(after));
            }
            info.SetTags();
        }

        private static void ApplyFields(ItemInfo info, ItemAdjustment entry)
        {
            foreach (var field in entry.Fields) field.Key.SetValue(info, field.Value);
            if (entry.Qualities.Count == 0) return;
            if (info.qualities == null) info.qualities = new List<CraftingQuality>();
            var qualities = info.qualities;
            foreach (var quality in entry.Qualities)
            {
                int first = qualities.FindIndex(value => value?.id == quality.Key);
                if (first < 0) qualities.Add(new CraftingQuality(quality.Key, quality.Value));
                else
                {
                    qualities[first] = new CraftingQuality(quality.Key, quality.Value);
                    for (int i = qualities.Count - 1; i > first; i--)
                        if (qualities[i]?.id == quality.Key) qualities.RemoveAt(i);
                }
            }
        }

        private static bool SameValue(object left, object right)
        {
            if (Equals(left, right)) return true;
            if (left is Recognition a && right is Recognition b) return a.min == b.min;
            if (left is List<CraftingQuality> qualities && right is List<CraftingQuality> otherQualities)
                return qualities.Select(value => (value?.id, value?.amount)).SequenceEqual(
                    otherQualities.Select(value => (value?.id, value?.amount)));
            if (left is List<LiquidStack> liquids && right is List<LiquidStack> otherLiquids)
                return liquids.Select(value => (value?.liquidId, value?.amount)).SequenceEqual(
                    otherLiquids.Select(value => (value?.liquidId, value?.amount)));
            if (left is Array array && right is Array other)
                return System.Collections.StructuralComparisons.StructuralEqualityComparer.Equals(array, other);
            return false;
        }

        internal static void RestoreTemplateFields(ItemInfo source, ItemInfo clone)
        {
            if (!Original.TryGetValue(source, out var original)) return;
            foreach (var field in original.Fields)
                if (SameValue(field.Key.GetValue(source), field.Value.Published))
                    field.Key.SetValue(clone, CustomItemBuilder.CopyItemField(field.Value.Before));
            clone.SetTags();
        }

        private sealed class OriginalFields
        {
            public OriginalFields() { }
            internal readonly Dictionary<FieldInfo, (object Before, object Published)> Fields =
                new Dictionary<FieldInfo, (object, object)>();
        }
    }

    [HarmonyPatch]
    internal static class CclItemAdjustmentPatch
    {
        private static bool Prepare() => CclContentBackend.GetItemAdjustmentTarget() != null;

        private static MethodBase TargetMethod() => CclContentBackend.GetItemAdjustmentTarget();

        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(string __0)
        {
            if (CustomItemRegistry.ItemsInitialized && !string.IsNullOrWhiteSpace(__0)) ItemAdjustments.Apply(__0.Trim());
        }
    }
}
