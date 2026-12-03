using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using ScavLib.i18n;
using UnityEngine;

namespace ScavLib.config
{
    /// <summary>Registers Mod settings in the native settings menu.</summary>
    public static class ModSettings
    {
        private static readonly Dictionary<string, ModSettingsGroup> GroupsById =
            new Dictionary<string, ModSettingsGroup>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<ConfigEntryBase, ModSetting> Entries = new Dictionary<ConfigEntryBase, ModSetting>();
        internal static IEnumerable<ModSettingsGroup> Groups => GroupsById.Values;
        internal static ModSetting FindRow(ConfigEntryBase entry) => Entries.TryGetValue(entry, out var row) ? row : null;
        internal static void AddRow(ModSetting row) => Entries.Add(row.Entry, row);

        /// <summary>Shows the supported entries already bound in the plugin's default config.</summary>
        public static ModSettingsGroup Discover(BaseUnityPlugin plugin, Func<ConfigEntryBase, bool> include = null)
        {
            if (plugin == null) throw new ArgumentNullException(nameof(plugin));
            var metadata = plugin.Info.Metadata;
            return RegisterGroup(metadata.GUID, "config", metadata.Name).Discover(plugin.Config, include);
        }

        /// <summary>Exposes an effective setting that uses the host's value while connected to a room.</summary>
        public static RoomSetting<T> SyncWithHost<T>(string owner, ConfigEntry<T> entry) => RoomSettings.Register(owner, entry);

        /// <summary>Calls the handler when a bound setting changes. The returned action unsubscribes it.</summary>
        public static Action Bind<T>(ConfigEntry<T> entry, Action<T> changed, bool invokeImmediately = false)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (changed == null) throw new ArgumentNullException(nameof(changed));
            if (invokeImmediately) changed(entry.Value);
            EventHandler listener = (_, __) => changed(entry.Value);
            entry.SettingChanged += listener;
            return () => entry.SettingChanged -= listener;
        }

        /// <summary>Creates a group with its own reset button. Use the plugin GUID as owner.</summary>
        public static ModSettingsGroup RegisterGroup(string owner, string id, ModSettingText title)
        {
            if (!IsId(owner)) throw new ArgumentException("Use a stable plugin GUID.", nameof(owner));
            if (!IsId(id)) throw new ArgumentException("Use a stable ASCII group ID.", nameof(id));
            if (string.IsNullOrWhiteSpace(title.Fallback)) throw new ArgumentException("Provide a group title.", nameof(title));
            var key = owner + ":" + id;
            if (GroupsById.ContainsKey(key)) throw new InvalidOperationException($"Settings group '{key}' is already registered.");
            var group = new ModSettingsGroup(owner, key, title.Bind(owner, $"sla.settings.{key}.title"));
            GroupsById.Add(key, group);
            return group;
        }

        private static bool IsId(string key) => !string.IsNullOrEmpty(key) && key.All(c =>
            (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-');
    }

    /// <summary>A literal label, or a game locale key with fallback text.</summary>
    public readonly struct ModSettingText
    {
        public string Key { get; }
        public string Fallback { get; }

        private ModSettingText(string key, string fallback)
        {
            Key = key;
            Fallback = fallback;
        }

        public static ModSettingText Localized(string key, string fallback) => new ModSettingText(key, fallback);
        public static implicit operator ModSettingText(string text) => new ModSettingText(null, text);

        internal ModSettingText Bind(string owner, string generatedKey)
        {
            if (Fallback == null) return this;
            var key = Key ?? generatedKey;
            return LocaleManager.DeclareString(owner, key, Fallback) ? new ModSettingText(key, Fallback) : new ModSettingText(null, Fallback);
        }

        internal string Resolve() => Key != null && Locale.currentLang?.other != null &&
            Locale.currentLang.other.TryGetValue(Key, out var value) && !string.IsNullOrEmpty(value) ? value : Fallback ?? "";
    }

    /// <summary>A stable saved value and a player-facing label for a dropdown choice.</summary>
    public readonly struct ModSettingChoice
    {
        public string Value { get; }
        public ModSettingText Label { get; }

        public ModSettingChoice(string value, ModSettingText label)
        {
            Value = value;
            Label = label;
        }
    }

    /// <summary>A group of native menu controls backed by the Mod's existing BepInEx config entries.</summary>
    public sealed partial class ModSettingsGroup
    {
        private readonly List<ModSetting> _rows = new List<ModSetting>();
        private readonly string _owner;
        internal string Id { get; }
        internal ModSettingText Title { get; }
        internal IReadOnlyList<ModSetting> Rows => _rows;
        internal Setting.SettingCategory Page { get; private set; } = Setting.SettingCategory.Game;
        internal bool OwnTab { get; private set; }

        internal ModSettingsGroup(string owner, string id, ModSettingText title)
        {
            _owner = owner;
            Id = id;
            Title = title;
        }

        /// <summary>Shows the group on one of the original settings pages.</summary>
        public ModSettingsGroup InNativePage(Setting.SettingCategory page)
        {
            if (!Enum.IsDefined(typeof(Setting.SettingCategory), page)) throw new ArgumentOutOfRangeException(nameof(page));
            Page = page;
            OwnTab = false;
            return this;
        }

        /// <summary>Gives this group a separate tab the next time the native menu opens.</summary>
        public ModSettingsGroup InOwnTab() { OwnTab = true; return this; }

        /// <summary>Exposes an existing typed value with an explicit reader and writer.</summary>
        public ModSettingsGroup Callback<T>(string id, T defaultValue, Func<T> read, Action<T> write, ModSettingText label,
            ModSettingText description = default, float min = 0f, float max = 100f, IReadOnlyList<ModSettingChoice> choices = null)
        {
            string address = ModData.Address(_owner, id);
            if (read == null) throw new ArgumentNullException(nameof(read));
            if (write == null) throw new ArgumentNullException(nameof(write));
            if (string.IsNullOrWhiteSpace(label.Fallback)) throw new ArgumentException("Provide a setting label.", nameof(label));
            if (_rows.Any(row => row.ControlId == id)) throw new InvalidOperationException($"Callback '{address}' already exists in this group.");
            ModSettingKind kind;
            Func<object, bool> accepts;
            var options = choices?.ToArray();
            switch (defaultValue)
            {
                case bool _: kind = ModSettingKind.Toggle; accepts = value => value is bool; break;
                case int _: kind = ModSettingKind.Integer; accepts = value => value is int i && i >= min && i <= max; break;
                case float _: kind = ModSettingKind.Slider; accepts = value => value is float f && f >= min && f <= max; break;
                case KeyCode _: kind = ModSettingKind.Keybind; accepts = value => value is KeyCode code && Enum.IsDefined(typeof(KeyCode), code); break;
                case string _ when options?.Length > 0:
                    kind = ModSettingKind.Dropdown;
                    if (options.Any(choice => string.IsNullOrEmpty(choice.Value)) || options.Select(choice => choice.Value).Distinct().Count() != options.Length)
                        throw new ArgumentException("Provide unique, nonempty callback choices.", nameof(choices));
                    accepts = value => value is string key && options.Any(choice => choice.Value == key);
                    break;
                case string _: kind = ModSettingKind.Text; accepts = value => value is string text && text.Length <= 256; break;
                default: throw new ArgumentException("Use a Boolean, integer, float, key or string callback value.", nameof(defaultValue));
            }
            if (!accepts(defaultValue) || (kind == ModSettingKind.Slider && !(min < max && !float.IsInfinity(min) && !float.IsInfinity(max))))
                throw new ArgumentException("Provide valid bounds and a default within them.", nameof(defaultValue));
            string keyPrefix = $"sla.settings.{Id}.{id}";
            var row = new ModSetting(null, kind, label.Bind(_owner, keyPrefix + ".label"), description.Bind(_owner, keyPrefix + ".description"),
                accepts, min, max, null, options, 256, null, id, () => read(), value => write((T)value), defaultValue);
            _rows.Add(row);
            return this;
        }

        public ModSettingsGroup Toggle(ConfigEntry<bool> entry, ModSettingText label, ModSettingText description = default) =>
            Add(entry, ModSettingKind.Toggle, label, description, value => value is bool);

        public ModSettingsGroup Slider(ConfigEntry<float> entry, ModSettingText label, float min, float max,
            ModSettingText description = default, Func<float, string> format = null)
        {
            if (float.IsNaN(min) || float.IsInfinity(min) || float.IsNaN(max) || float.IsInfinity(max) || min >= max)
                throw new ArgumentException("Slider bounds must be finite and increasing.");
            return Add(entry, ModSettingKind.Slider, label, description, value => value is float number && number >= min && number <= max,
                minimum: min, maximum: max, format: format);
        }

        public ModSettingsGroup Integer(ConfigEntry<int> entry, ModSettingText label, int min, int max,
            ModSettingText description = default)
        {
            if (min > max) throw new ArgumentException("Integer bounds must be increasing.");
            return Add(entry, ModSettingKind.Integer, label, description, value => value is int number && number >= min && number <= max);
        }

        public ModSettingsGroup Dropdown(ConfigEntry<string> entry, ModSettingText label, IReadOnlyList<ModSettingChoice> choices,
            ModSettingText description = default)
        {
            if (choices == null) throw new ArgumentNullException(nameof(choices));
            var copy = choices.ToArray();
            if (copy.Length == 0 || copy.Any(choice => string.IsNullOrEmpty(choice.Value) || !IsConfigText(choice.Value) ||
                string.IsNullOrWhiteSpace(choice.Label.Fallback)) ||
                copy.Select(choice => choice.Value).Distinct(StringComparer.Ordinal).Count() != copy.Length)
                throw new ArgumentException("Dropdown choices need unique nonempty values and labels.", nameof(choices));
            return Add(entry, ModSettingKind.Dropdown, label, description,
                value => value is string key && copy.Any(choice => choice.Value == key), choices: copy);
        }

        public ModSettingsGroup Text(ConfigEntry<string> entry, ModSettingText label, int maxLength = 256,
            ModSettingText description = default)
        {
            if (maxLength <= 0) throw new ArgumentOutOfRangeException(nameof(maxLength));
            return Add(entry, ModSettingKind.Text, label, description,
                value => value is string text && text.Length <= maxLength && IsConfigText(text), maxLength: maxLength);
        }

        /// <summary>Exposes a configurable key code, with Escape to cancel and Delete to clear the binding.</summary>
        public ModSettingsGroup Keybind(ConfigEntry<KeyCode> entry, ModSettingText label, ModSettingText description = default) =>
            Add(entry, ModSettingKind.Keybind, label, description, value => value is KeyCode key && Enum.IsDefined(typeof(KeyCode), key));

        /// <summary>Restores the bound entries to their declared defaults.</summary>
        public void Reset()
        {
            foreach (var row in _rows) row.Apply(row.DefaultValue, persist: false);
            foreach (var config in _rows.Where(row => row.Entry != null).Select(row => row.Entry.ConfigFile).Distinct())
                if (!config.SaveOnConfigSet) config.Save();
        }

        // BepInEx trims its unquoted config values when reading them back.
        private static bool IsConfigText(string value) => value == value.Trim() && value.IndexOf('\r') < 0 && value.IndexOf('\n') < 0;

        private ModSettingsGroup Add(ConfigEntryBase entry, ModSettingKind kind, ModSettingText label, ModSettingText description,
            Func<object, bool> accepts, float minimum = 0, float maximum = 0, Func<float, string> format = null,
            ModSettingChoice[] choices = null, int maxLength = 0, object[] choiceValues = null)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (string.IsNullOrWhiteSpace(label.Fallback)) throw new ArgumentException("Provide a setting label.", nameof(label));
            if (!ModSetting.Accepts(entry, accepts, entry.DefaultValue))
                throw new ArgumentException($"Default value for '{entry.Definition}' is invalid for its control.", nameof(entry));
            if (ModSettings.FindRow(entry) != null)
                throw new InvalidOperationException($"Config entry '{entry.Definition}' already has a Mod settings row.");
            var key = $"sla.settings.{Id}.{Uri.EscapeDataString(entry.Definition.Section)}:{Uri.EscapeDataString(entry.Definition.Key)}";
            label = label.Bind(_owner, key + ".label");
            description = description.Bind(_owner, key + ".description");
            if (choices != null)
            {
                for (int index = 0; index < choices.Length; index++)
                {
                    var choice = choices[index];
                    choices[index] = new ModSettingChoice(choice.Value,
                        choice.Label.Bind(_owner, key + ".choice." + Uri.EscapeDataString(choice.Value)));
                }
            }
            var row = new ModSetting(entry, kind, label, description, accepts, minimum, maximum, format, choices, maxLength, choiceValues);
            if (!row.Accepts(entry.BoxedValue)) row.Apply(entry.DefaultValue);
            ModSettings.AddRow(row);
            _rows.Add(row);
            return this;
        }
    }

    internal enum ModSettingKind { Toggle, Slider, Integer, Dropdown, Text, Keybind, Number }

    internal sealed class ModSetting
    {
        internal readonly ConfigEntryBase Entry;
        internal readonly ModSettingKind Kind;
        internal readonly ModSettingText Label;
        internal readonly ModSettingText Description;
        internal readonly float Minimum;
        internal readonly float Maximum;
        internal readonly Func<float, string> Format;
        internal readonly ModSettingChoice[] Choices;
        internal readonly object[] ChoiceValues;
        internal readonly int MaxLength;
        private readonly Func<object, bool> _accepts;
        private readonly Func<object> _read;
        private readonly Action<object> _write;
        internal readonly string ControlId;
        internal readonly object DefaultValue;

        internal ModSetting(ConfigEntryBase entry, ModSettingKind kind, ModSettingText label, ModSettingText description,
            Func<object, bool> accepts, float minimum, float maximum, Func<float, string> format, ModSettingChoice[] choices,
            int maxLength, object[] choiceValues, string id = null, Func<object> read = null, Action<object> write = null, object defaultValue = null)
        {
            Entry = entry;
            ControlId = id ?? $"{entry.Definition.Section}/{entry.Definition.Key}";
            DefaultValue = entry?.DefaultValue ?? defaultValue;
            _read = read ?? (() => Entry.BoxedValue);
            _write = write ?? (value => Entry.BoxedValue = value);
            Kind = kind;
            Label = label;
            Description = description;
            _accepts = accepts;
            Minimum = minimum;
            Maximum = maximum;
            Format = format;
            Choices = choices;
            ChoiceValues = choiceValues ?? choices?.Select(choice => (object)choice.Value).ToArray();
            MaxLength = maxLength;
        }

        internal static bool Accepts(ConfigEntryBase entry, Func<object, bool> predicate, object value) => predicate(value) &&
            (entry?.Description.AcceptableValues == null || entry.Description.AcceptableValues.IsValid(value));

        internal bool Accepts(object value) => Accepts(Entry, _accepts, value);
        internal RoomSettingBinding RoomBinding => Entry == null ? null : RoomSettings.Find(Entry);

        internal object DisplayValue
        {
            get
            {
                object value = RoomBinding?.Value ?? _read();
                return Accepts(value) ? value : DefaultValue;
            }
        }

        internal void Apply(object value, bool persist = true)
        {
            if (RoomBinding?.HasHostValue == true || !Accepts(value) || Equals(_read(), value)) return;
            _write(value);
            if (persist && Entry != null && !Entry.ConfigFile.SaveOnConfigSet) Entry.ConfigFile.Save();
        }
    }
}
