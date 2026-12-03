using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using ScavLib.content;

namespace ScavLib.item
{
    /// <summary>Declares field edits for an existing native or mod item without replacing its definition.</summary>
    public sealed class ItemAdjustmentBuilder
    {
        private readonly string _itemId;
        private readonly string _owner;
        private readonly Dictionary<FieldInfo, object> _fields = new Dictionary<FieldInfo, object>();
        private readonly Dictionary<string, float> _qualities = new Dictionary<string, float>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _invalid = new Dictionary<string, string>(StringComparer.Ordinal);
        private Action<ItemInfo> _edit;
        private int _priority;
        private ItemAdjustment _registered;

        private ItemAdjustmentBuilder(string itemId, string owner)
        {
            _itemId = itemId;
            _owner = owner;
        }

        public static ItemAdjustmentBuilder Create(string itemId, string owner) => new ItemAdjustmentBuilder(itemId, owner);

        /// <summary>Overrides a public numeric, boolean or text field on the base ItemInfo.</summary>
        public ItemAdjustmentBuilder Set<T>(Expression<Func<ItemInfo, T>> selector, T value)
        {
            EnsureEditable();
            if (!(selector?.Body is MemberExpression member) || member.Expression != selector.Parameters[0] ||
                !(member.Member is FieldInfo field) || field.DeclaringType != typeof(ItemInfo) || field.IsInitOnly ||
                !field.IsPublic || !IsSupported(field.FieldType))
            {
                _invalid["fields"] = "Select a public scalar ItemInfo field directly, for example item => item.weight.";
                return this;
            }
            _fields[field] = value;
            return this;
        }

        /// <summary>Adds or updates the exact level of one crafting quality, keeping other qualities.</summary>
        public ItemAdjustmentBuilder WithQuality(string qualityId, float level = 1f)
        {
            EnsureEditable();
            if (!ContentRegistrationResult.IsValidId(qualityId))
                _invalid["qualities"] = "Provide a valid crafting quality ID.";
            else _qualities[qualityId] = level;
            return this;
        }

        /// <summary>Edits a snapshot of the native definition, including its actions and subtype fields.</summary>
        /// <remarks>Write only to the supplied definition. The edit is evaluated whenever the catalog is rebuilt.</remarks>
        public ItemAdjustmentBuilder Edit(Action<ItemInfo> edit)
        {
            EnsureEditable();
            _edit += edit ?? throw new ArgumentNullException(nameof(edit));
            return this;
        }

        /// <summary>Higher priority wins a shared field. Equal priorities use ordinal Mod GUID order.</summary>
        public ItemAdjustmentBuilder WithPriority(int priority)
        {
            EnsureEditable();
            _priority = priority;
            return this;
        }

        public ContentRegistrationResult RegistrationResult => _registered?.Result ?? _rejected;
        private ContentRegistrationResult _rejected;

        public bool Register() => Register(out _);

        public bool Register(out string error)
        {
            ContentReloadTransaction.RequirePublication();
            HotReload.RequireMainThread();
            if (_registered == null)
            {
                var declaration = Snapshot();
                var issue = declaration.Issues.FirstOrDefault();
                if (issue.Message != null)
                    _rejected = ContentRegistrationResult.Failed("item-adjustment", _itemId, declaration.Owner, issue.Message, issue.Path, issue.Code);
                else if (!ItemAdjustments.TryAdd(declaration))
                    _rejected = ContentRegistrationResult.Failed("item-adjustment", _itemId, declaration.Owner,
                        "This Mod already declared an adjustment for the item.", "owner", "DuplicateItemAdjustment");
                else _registered = declaration;
            }
            error = RegistrationResult.Error;
            return RegistrationResult.Accepted;
        }

        internal ContentPreflightDefinition SnapshotForPreflight()
        {
            var entry = _registered ?? Snapshot();
            return new ContentPreflightDefinition("item-adjustment", entry.ItemId, entry.Owner) { ItemAdjustment = entry };
        }

        private ItemAdjustment Snapshot()
        {
            string owner = ContentRegistrationResult.ResolveOwner(_owner);
            var issues = new List<(string Code, string Path, string Message)>();
            if (!ContentRegistrationResult.IsValidId(_itemId)) issues.Add(("InvalidId", "id", "Provide the exact ID of an existing item."));
            if (string.IsNullOrWhiteSpace(owner)) issues.Add(("MissingOwner", "owner", ContentRegistrationResult.MissingOwnerError));
            if (_fields.Count == 0 && _qualities.Count == 0 && _edit == null)
                issues.Add(("EmptyItemAdjustment", "fields", "Provide at least one field, quality or edit."));
            foreach (var problem in _invalid) issues.Add(("InvalidItemAdjustment", problem.Key, problem.Value));
            foreach (var field in _fields)
            {
                if (field.Value == null) issues.Add(("InvalidItemAdjustment", field.Key.Name, "Provide a non-null field value."));
                else if (field.Value is float number && (!Finite(number) || field.Key.Name == nameof(ItemInfo.weight) && number <= 0f))
                    issues.Add(("InvalidItemAdjustment", field.Key.Name, "Use a finite value and a positive item weight."));
            }
            foreach (var quality in _qualities)
                if (!Finite(quality.Value) || quality.Value <= 0f)
                    issues.Add(("InvalidItemAdjustment", "qualities." + quality.Key, "Use a finite positive crafting quality level."));

            return new ItemAdjustment(_itemId, owner, _priority, new Dictionary<FieldInfo, object>(_fields),
                new Dictionary<string, float>(_qualities, StringComparer.Ordinal), _edit, issues.ToArray());
        }

        private static bool IsSupported(Type type) => type == typeof(float) || type == typeof(int) ||
            type == typeof(byte) || type == typeof(bool) || type == typeof(string);

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private void EnsureEditable()
        {
            if (_registered != null) throw new InvalidOperationException("The item adjustment has already been submitted.");
        }
    }

    internal sealed class ItemAdjustment
    {
        internal readonly string ItemId;
        internal readonly string Owner;
        internal readonly int Priority;
        internal readonly IReadOnlyDictionary<FieldInfo, object> Fields;
        internal readonly IReadOnlyDictionary<string, float> Qualities;
        internal readonly Action<ItemInfo> Edit;
        internal readonly (string Code, string Path, string Message)[] Issues;
        internal ContentRegistrationResult Result { get; set; }
        internal IEnumerable<string> Paths => Fields.Keys.Select(member => member.Name).Concat(Qualities.Keys.Select(id => "qualities." + id));

        internal object ValueAt(string path) => path.StartsWith("qualities.", StringComparison.Ordinal)
            ? (object)Qualities[path.Substring("qualities.".Length)]
            : Fields.First(member => member.Key.Name == path).Value;

        internal ItemAdjustment(string itemId, string owner, int priority, IReadOnlyDictionary<FieldInfo, object> fields,
            IReadOnlyDictionary<string, float> qualities, Action<ItemInfo> edit, (string Code, string Path, string Message)[] issues)
        {
            ItemId = itemId;
            Owner = owner;
            Priority = priority;
            Fields = fields;
            Qualities = qualities;
            Edit = edit;
            Issues = issues;
            Result = ContentRegistrationResult.Pending.ForContent("item-adjustment", itemId, owner);
        }
    }
}
