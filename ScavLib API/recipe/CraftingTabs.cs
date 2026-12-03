using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using ScavLib.content;
using UnityEngine;

namespace ScavLib.recipe
{
    /// <summary>Defines a tab inside the native crafting panel. Its owner-qualified ID is portable between installations.</summary>
    public sealed class CraftingTabBuilder
    {
        private readonly string _owner, _key;
        private string _title, _localeKey;
        private Sprite _icon;
        private int _order;
        public ContentRegistrationResult RegistrationResult { get; private set; }

        private CraftingTabBuilder(string key, string owner) { _key = key; _owner = owner; _title = key; }
        public static CraftingTabBuilder Create(string key, string owner) => new CraftingTabBuilder(key, owner);
        public string Id => CraftingTabs.QualifyId(_owner, _key);
        public CraftingTabBuilder Title(string title, string localeKey = null) { _title = title; _localeKey = localeKey; return this; }
        public CraftingTabBuilder Icon(Sprite sprite) { _icon = sprite; return this; }
        public CraftingTabBuilder Order(int order) { _order = order; return this; }

        internal Definition Snapshot() => new Definition(Id, ContentRegistrationResult.ResolveOwner(_owner), _title, _localeKey, _icon, _order,
            string.IsNullOrWhiteSpace(_owner) ? ("owner", ContentRegistrationResult.MissingOwnerError) :
            (!ContentRegistrationResult.IsSimpleId(_key) || !ContentRegistrationResult.IsSimpleId(ContentRegistrationResult.ResolveOwner(_owner))
                ? ("id", "Use a valid owner GUID and a simple tab key.") : string.IsNullOrWhiteSpace(_title)
                ? ("title", "Provide a display title.") : !ReferenceEquals(_icon, null) && !_icon
                ? ("icon", "The icon is no longer available.") : (null, null)));

        internal ContentPreflightDefinition SnapshotForPreflight() => new ContentPreflightDefinition("craftingTab", Id, _owner)
        { CraftingTab = Snapshot(), AlreadyAccepted = RegistrationResult.Accepted };

        public ContentRegistrationResult Register()
        {
            ContentReloadTransaction.RequirePublication();
            if (RegistrationResult.Accepted) return RegistrationResult;
            var entry = Snapshot();
            var issue = CraftingTabs.Check(entry, Array.Empty<Definition>());
            if (issue.Path != null) return RegistrationResult = ContentRegistrationResult.Failed("craftingTab", entry.Id, entry.Owner, issue.Message, issue.Path, issue.Code);
            CraftingTabs.Add(entry);
            return RegistrationResult = ContentRegistrationResult.Registered.ForContent("craftingTab", entry.Id, entry.Owner);
        }

        internal sealed class Definition
        {
            internal readonly string Id, Owner, Title, LocaleKey;
            internal readonly Sprite Icon;
            internal readonly int Order;
            internal readonly (string Path, string Message) Error;

            internal Definition(string id, string owner, string title, string localeKey, Sprite icon, int order, (string, string) error)
            {
                (Id, Owner, Title, LocaleKey, Icon, Order, Error) = (id, owner, title, localeKey, icon, order, error);
            }

            internal string DisplayTitle
            {
                get
                {
                    string text = string.IsNullOrWhiteSpace(LocaleKey) ? null : Locale.GetOther(LocaleKey);
                    return string.IsNullOrWhiteSpace(text) || text == LocaleKey ? Title : text;
                }
            }
        }
    }

    public static class CraftingTabs
    {
        private static readonly Dictionary<string, CraftingTabBuilder.Definition> Tabs =
            new Dictionary<string, CraftingTabBuilder.Definition>(StringComparer.OrdinalIgnoreCase);
        internal static int Revision { get; private set; }
        internal static IEnumerable<CraftingTabBuilder.Definition> Definitions => Tabs.Values.OrderBy(tab => tab.Order)
            .ThenBy(tab => tab.Id, StringComparer.OrdinalIgnoreCase);

        public static string QualifyId(string owner, string key) => $"{ContentRegistrationResult.ResolveOwner(owner)}:{key}";
        public static bool IsRegistered(string id) => id != null && Tabs.ContainsKey(id);

        internal static bool IsValidId(string id)
        {
            if (id == null) return false;
            var parts = id.Split(':');
            return parts.Length == 2 && parts.All(ContentRegistrationResult.IsSimpleId);
        }

        internal static (string Code, string Path, string Message) Check(CraftingTabBuilder.Definition entry,
            IEnumerable<CraftingTabBuilder.Definition> others)
        {
            if (entry.Error.Path != null) return ("InvalidCraftingTab", entry.Error.Path, entry.Error.Message);
            if (IsRegistered(entry.Id) || others.Any(other => string.Equals(other.Id, entry.Id, StringComparison.OrdinalIgnoreCase)))
                return ("IdConflict", "id", "A crafting tab already uses this ID.");
            return default;
        }

        internal static void Add(CraftingTabBuilder.Definition entry) { Tabs.Add(entry.Id, entry); Revision++; }

        /// <summary>Refreshes the open native crafting panel after a mod changes an unlock condition.</summary>
        public static void Refresh()
        {
            if (PlayerCamera.main && PlayerCamera.main.craftingPanel && PlayerCamera.main.craftingPanel.activeInHierarchy)
                PlayerCamera.main.RefreshRecipeList();
        }
    }

    /// <summary>Stores SLA presentation and access rules independently of native category numbers.</summary>
    internal static class RecipeAccess
    {
        internal sealed class Rules
        {
            internal readonly string TabId, LockedMessage;
            internal readonly Func<Body, bool> Unlock;
            internal bool Warned;

            internal Rules(string tabId, Func<Body, bool> unlock, string lockedMessage)
            { TabId = tabId; Unlock = unlock; LockedMessage = lockedMessage; }
        }

        private static readonly ConditionalWeakTable<Recipe, Rules> Entries = new ConditionalWeakTable<Recipe, Rules>();
        private static readonly Dictionary<string, ResultLock[]> ResultLocks =
            new Dictionary<string, ResultLock[]>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> ResultLockKeys = new HashSet<string>(StringComparer.Ordinal);

        internal static Rules Get(Recipe recipe) => recipe != null && Entries.TryGetValue(recipe, out var entry) ? entry : null;

        internal static void Set(Recipe recipe, Rules rules)
        {
            Entries.Remove(recipe);
            if (rules != null) Entries.Add(recipe, rules);
        }

        internal static void Copy(Recipe from, Recipe to) { if (from != to) Set(to, Get(from)); }

        internal static IDisposable RegisterResultLock(string address, string resultId, Func<Body, bool> unlock, string message)
        {
            if (!ResultLockKeys.Add(address))
                throw new InvalidOperationException($"Recipe result lock '{address}' already exists.");
            var registration = new ResultLock(address, resultId, new Rules(null, unlock, message));
            ResultLocks.TryGetValue(resultId, out var existing);
            ResultLocks[resultId] = existing == null ? new[] { registration } : existing.Append(registration).ToArray();
            return registration;
        }

        internal static bool HasUnlock(Recipe recipe) =>
            Get(recipe)?.Unlock != null || (recipe?.result?.id is string id && ResultLocks.ContainsKey(id));

        internal static (string Code, string Path, string Message) Check(Rules rules, string recipeId, Func<string, bool> hasTab)
        {
            if (rules == null) return default;
            if (rules.TabId != null && (!CraftingTabs.IsValidId(rules.TabId) || !hasTab(rules.TabId)))
                return ("UnknownCraftingTab", "craftingTab", $"Unknown crafting tab '{rules.TabId}'. Register the tab before the recipe.");
            if (!ContentRegistrationResult.IsValidId(recipeId))
                return ("MissingRecipeId", "id", "Give recipes with a custom tab or unlock condition a stable ID.");
            if (rules.Unlock != null && string.IsNullOrWhiteSpace(rules.LockedMessage))
                return ("InvalidRecipeUnlock", "unlock.message", "Provide a message for the locked recipe.");
            return default;
        }

        internal static bool CanCraft(Recipe recipe, Body actor, out string lockedMessage)
        {
            string resultId = recipe?.result?.id;
            if (!CheckUnlock(Get(recipe), actor, resultId, out lockedMessage)) return false;
            if (resultId != null && ResultLocks.TryGetValue(resultId, out var registrations))
                foreach (var registration in registrations)
                    if (!CheckUnlock(registration.Rule, actor, resultId, out lockedMessage)) return false;
            return true;
        }

        private static bool CheckUnlock(Rules rules, Body actor, string resultId, out string lockedMessage)
        {
            lockedMessage = null;
            if (rules?.Unlock == null) return true;
            try { if (actor && rules.Unlock(actor)) return true; }
            catch (Exception ex)
            {
                if (!rules.Warned) ScavLibPlugin.Log?.LogWarning($"[ScavLib] Recipe unlock check for '{resultId}' failed: {ex.Message}");
                rules.Warned = true;
            }
            lockedMessage = rules.LockedMessage;
            return false;
        }

        private sealed class ResultLock : IDisposable
        {
            private readonly string _address, _resultId;
            private bool _disposed;
            internal Rules Rule { get; }

            internal ResultLock(string address, string resultId, Rules rule)
            {
                _address = address;
                _resultId = resultId;
                Rule = rule;
            }

            public void Dispose()
            {
                if (_disposed) return;
                ContentReloadTransaction.RequirePublication();
                HotReload.RequireMainThread();
                var remaining = ResultLocks[_resultId].Where(entry => entry != this).ToArray();
                if (remaining.Length == 0) ResultLocks.Remove(_resultId);
                else ResultLocks[_resultId] = remaining;
                ResultLockKeys.Remove(_address);
                _disposed = true;
                CraftingTabs.Refresh();
            }
        }

    }
}
