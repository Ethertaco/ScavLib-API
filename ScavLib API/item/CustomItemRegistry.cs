using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using ScavLib.i18n;
using ScavLib.compat.ccl;
using ScavLib.content;

namespace ScavLib.item
{
    /// <summary>Registers mod items and injects their definitions into the game.</summary>
    /// <remarks>
    /// The registry checks ownership before checking the native item table.
    /// The same owner may replace its definition. Conflicts with another owner
    /// or an existing native ID reject the registration.
    /// Registrations after item setup refresh the item's tags and the loot pool.
    /// </remarks>
    public static class CustomItemRegistry
    {
        // id (case-insensitive) → CustomItem
        private static readonly Dictionary<string, CustomItem> _items
            = new Dictionary<string, CustomItem>(StringComparer.OrdinalIgnoreCase);

        // Set once Item.SetupItems has run and GlobalItems exists.
        internal static bool ItemsInitialized { get; set; } = false;

        internal static void CaptureReload(ContentReloadTransaction transaction) => transaction.Capture(_items);

        internal static void RetireReloadItem(string owner, string id)
        {
            if (!_items.TryGetValue(id, out var entry) || !string.Equals(owner, entry.Owner, StringComparison.OrdinalIgnoreCase)) return;
            _items.Remove(id);
            patches.UtilsCreatePatch.ForgetPreview(id);
            Item.GlobalItems.Remove(id);
            CclContentBackend.ForgetReloadItem(id);
            LocaleManager.RetireReloadItemText(owner, id);
        }

        // Public API — register (new path)

        public static bool TryRegister(CustomItem item, out string error) => TryRegister(item, out error, out _, out _);

        internal static bool TryRegister(CustomItem item, out string error, out string path, out string code)
        {
            ContentReloadTransaction.RequirePublication();
            error = null;
            code = "InvalidDefinition";
            path = item == null ? "definition" : string.IsNullOrEmpty(item.Id) ? "id" :
                item.Info == null ? "info" : "template";

            if (item == null)
            { error = "CustomItem is null."; Err(error); return false; }

            if (string.IsNullOrEmpty(item.Id))
            { error = "CustomItem id is null or empty."; Err(error); return false; }

            if (item.Info == null)
            { error = $"CustomItem '{item.Id}' has null ItemInfo."; Err(error); return false; }

            if (string.IsNullOrEmpty(item.TemplateId))
            { error = $"CustomItem '{item.Id}' has null/empty TemplateId."; Err(error); return false; }

            path = "id";
            code = "IdConflict";
            // Check ownership first because the native table can contain our prior entry.
            bool isIdempotentReRegister = false;

            if (_items.TryGetValue(item.Id, out var existing))
            {
                if (string.Equals(existing.Owner, item.Owner, StringComparison.OrdinalIgnoreCase))
                {
                    if (existing.Id != item.Id)
                    {
                        error = $"Use the original ID casing '{existing.Id}'.";
                        Err(error);
                        return false;
                    }
                    ScavLibPlugin.Log.LogWarning(
                        $"[CustomItemRegistry] '{item.Id}' re-registered by same owner " +
                        $"'{item.Owner}'. Overwriting previous definition (idempotent).");
                    isIdempotentReRegister = true;
                }
                else
                {
                    error = $"Item id '{item.Id}' is already registered by mod " +
                            $"'{existing.Owner ?? "<unknown>"}'. Mod '{item.Owner}' " +
                            $"cannot claim it. Use a mod-prefixed id.";
                    Err(error);
                    return false;
                }
            }

            if (!isIdempotentReRegister && Item.GlobalItems?.ContainsKey(item.Id) == true)
            {
                error = $"Item id '{item.Id}' collides with a vanilla/registered " +
                        $"GlobalItems entry. Choose a unique id (prefix with your " +
                        $"mod name, e.g. '{item.Owner}_{item.Id}').";
                Err(error);
                return false;
            }

            // Soft naming convention warning (advisory only).
            if (!string.IsNullOrEmpty(item.Owner) &&
                !item.Id.StartsWith(item.Owner + "_", StringComparison.OrdinalIgnoreCase) &&
                !item.Id.Contains("_"))
            {
                ScavLibPlugin.Log.LogWarning(
                    $"[CustomItemRegistry] Item id '{item.Id}' has no mod prefix. " +
                    $"Convention is '<modname>_<itemid>' to avoid cross-mod collisions.");
            }

            if (CclContentBackend.Selected && !CclContentBackend.TryRegisterItem(item, out error))
            {
                path = "backend";
                code = "BackendRejected";
                Err($"Cannot publish '{item.Id}': {error}");
                return false;
            }

            _items[item.Id] = item;
            patches.UtilsCreatePatch.ForgetPreview(item.Id);

            // Register i18n strings (flushed into Locale on language load).
            LocaleManager.RegisterItem(item.Owner, item.Id, item.DisplayNames, item.Descriptions, item.Info.fullName, item.Info.description);
            LocalePatches.ApplyItemText(item.Id, item.Info);
            if (Item.GlobalItems?.TryGetValue(item.Id, out var published) == true) LocalePatches.ApplyItemText(item.Id, published);

            // Apply late registrations immediately so spawning and loot see the new definition.
            if (!CclContentBackend.Selected && ItemsInitialized && Item.GlobalItems != null)
            {
                Item.GlobalItems[item.Id] = item.Info;
                try
                {
                    item.Info.SetTags();
                }
                catch (Exception ex)
                {
                    ScavLibPlugin.Log.LogError(
                        $"[CustomItemRegistry] SetTags() failed for late-registered " +
                        $"'{item.Id}': {ex}");
                }
                try
                {
                    ItemAdjustments.Apply(item.Id);
                    ItemLootPool.InitializePool();
                }
                catch (Exception ex)
                {
                    ScavLibPlugin.Log.LogError(
                        $"[CustomItemRegistry] ItemLootPool rebuild failed after " +
                        $"late-registration of '{item.Id}': {ex}");
                }
            }
            else if (CclContentBackend.Selected && ItemsInitialized)
            {
                ItemAdjustments.Apply(item.Id);
            }

            ScavLibPlugin.Log.LogInfo(
                $"[CustomItemRegistry] {(isIdempotentReRegister ? "Re-registered" : "Registered")} " +
                $"item '{item.Id}' (owner: {item.Owner ?? "<none>"}, template: {item.TemplateId}).");
            return true;
        }

        // Public API — queries

        public static bool Contains(string id)
            => !string.IsNullOrEmpty(id) && _items.ContainsKey(id);

        public static bool TryGet(string id, out CustomItem item)
            => _items.TryGetValue(id ?? "", out item);

        internal static bool TryGetRuntime(string id, out CustomItem item) =>
            TryGet(id, out item) || network.RoomContent.TryGetItem(id, out item);

        public static string GetOwner(string id)
            => _items.TryGetValue(id ?? "", out var i) ? i.Owner : null;

        public static IReadOnlyList<(string id, string owner)> GetAllRegistered()
        {
            var list = new List<(string, string)>(_items.Count);
            foreach (var kv in _items) list.Add((kv.Key, kv.Value.Owner));
            return list;
        }

        public static IEnumerable<string> GetAllIds() => new List<string>(_items.Keys);

        // Internal — injection (called by ItemSetupItemsPatch)

        /// <summary>
        /// Inject all registered ItemInfos into Item.GlobalItems. Called from
        /// the Item.SetupItems Postfix BEFORE ItemLootPool.InitializePool() so
        /// custom items land in their category's loot pool automatically.
        ///
        /// After all infos are injected, run a second pass
        /// that calls SetTags() on each one. ItemInfo.actualTags is private
        /// and stays null until SetTags() is invoked; Item.Start() reads
        /// Stats.HasTag("cangetwet") on the very first frame, which would
        /// NRE on the unset actualTags array.
        /// </summary>
        internal static void FlushIntoGlobalItems()
        {
            ItemsInitialized = true;

            if (Item.GlobalItems == null)
            {
                ScavLibPlugin.Log.LogError(
                    "[CustomItemRegistry] Item.GlobalItems is null; cannot inject.");
                return;
            }

            // Add all custom definitions to the native item table.
            foreach (var kv in _items)
            {
                if (Item.GlobalItems.ContainsKey(kv.Key))
                {
                    Item.GlobalItems[kv.Key] = kv.Value.Info; // overwrite-on-collision
                    ScavLibPlugin.Log.LogInfo(
                        $"[CustomItemRegistry] Overwrote GlobalItems['{kv.Key}'].");
                }
                else
                {
                    Item.GlobalItems.Add(kv.Key, kv.Value.Info);
                }
            }

            // Build tag lookups after every definition is available.
            int tagSetupOk = 0;
            int tagSetupFail = 0;
            foreach (var kv in _items)
            {
                try
                {
                    kv.Value.Info.SetTags();
                    tagSetupOk++;
                }
                catch (Exception ex)
                {
                    tagSetupFail++;
                    ScavLibPlugin.Log.LogError(
                        $"[CustomItemRegistry] SetTags() failed for '{kv.Key}': {ex}");
                }
            }

            ScavLibPlugin.Log.LogInfo(
                $"[CustomItemRegistry] Injected {_items.Count} custom item(s) " +
                $"into GlobalItems. SetTags: {tagSetupOk} ok, {tagSetupFail} failed.");
        }

        // Legacy item definition registration kept for source compatibility.

        [Obsolete("Use CustomItemBuilder. This overload only registers a definition " +
                  "and cannot spawn an instance (no template/sprite).")]
        public static void RegisterItem(string id, ItemInfo info, bool overwrite = false)
        {
            if (string.IsNullOrEmpty(id) || info == null)
            {
                ScavLibPlugin.Log.LogError(
                    "[CustomItemRegistry] Legacy RegisterItem called with null id/info.");
                return;
            }

            var legacy = new CustomItem(
                id, null, info, null,
                ItemTemplate.SimpleItem.ToResourceId(),
                null, null, null, null);

            if (!CclContentBackend.Selected && overwrite && _items.ContainsKey(id)) _items[id] = legacy;
            else TryRegister(legacy, out _);
        }

        private static void Err(string msg) => ScavLibPlugin.Log.LogError($"[CustomItemRegistry] {msg}");
    }
}
