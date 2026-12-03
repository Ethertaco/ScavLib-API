using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScavLib.compat.casmp;
using ScavLib.network;

namespace ScavLib.config
{
    /// <summary>Adds typed settings to the game's new-run menu. Values travel with the run.</summary>
    public static class ModRunSettings
    {
        internal const string SaveKey = "com.kanisuko.scavlib:run-settings";
        private static readonly Dictionary<string, RunSettingsGroup> GroupsById = new Dictionary<string, RunSettingsGroup>(StringComparer.Ordinal);
        private static string _lastPayload;
        private static JObject _lastValues;
        private static readonly Dictionary<RunOption, object> Applied = new Dictionary<RunOption, object>();
        private static WorldGeneration _appliedWorld;
        private static ModSnapshot _snapshot;
        private static bool _snapshotDirty;
        private static int _optionCount;
        private static int _appliedCount;
        private static string _appliedPayload;

        internal static IEnumerable<RunSettingsGroup> Groups => GroupsById.Values;

        public static RunSettingsGroup RegisterGroup(string owner, string id, ModSettingText title)
        {
            string address = ModData.Address(owner, id);
            if (string.IsNullOrWhiteSpace(title.Fallback)) throw new ArgumentException("Provide a group title.", nameof(title));
            if (GroupsById.ContainsKey(address)) throw new InvalidOperationException($"Run settings group '{address}' is already registered.");
            var group = new RunSettingsGroup(address, title);
            GroupsById.Add(address, group);
            _snapshot = _snapshot ?? ModNetwork.RegisterSnapshot("com.kanisuko.scavlib", "run-settings", 1, Capture, Apply);
            return group;
        }

        internal static Dictionary<string, object> Current => WorldGeneration.world
            ? WorldGeneration.runSettings : PreRunScript.instance?.runSettings;

        internal static bool CanEdit(PreRunScript menu) => menu && menu.runSettings != null &&
            !WorldGeneration.world && !TogetherSession.IsRemoteClient &&
            !ReferenceEquals(WorldGeneration.runSettings, menu.runSettings);

        private static Dictionary<string, object> Running => WorldGeneration.world && WorldGeneration.world.worldExists &&
            !WorldGeneration.world.generatingWorld ? WorldGeneration.runSettings : null;

        internal static bool TrySet(RunOption option, object value)
        {
            var settings = Running;
            if (settings == null || TogetherSession.IsRemoteClient || !option.Accepts(value)) return false;
            if (!Equals(option.Read(settings), value))
            {
                Write(Writable(settings), option.Address, value);
                _snapshotDirty |= ModNetwork.IsHost;
                ApplyCurrent();
            }
            return true;
        }

        private static Dictionary<string, object> Writable(Dictionary<string, object> settings)
        {
            // Sandbox startup may point directly at the shared default preset.
            if (RunSettings.presets.Any(preset => ReferenceEquals(preset.presetValues, settings)))
                WorldGeneration.runSettings = settings = new Dictionary<string, object>(settings);
            return settings;
        }

        private static JToken Capture() => ReadValues(Running) ?? new JObject();

        private static void Apply(int version, JToken payload)
        {
            var settings = Running;
            if (version != 1 || !(payload is JObject values) || settings == null || !ModNetwork.IsClient) return;
            string encoded = ModData.Encode(values);
            if (settings.TryGetValue(SaveKey, out var previous) && Equals(previous, encoded)) return;
            Writable(settings)[SaveKey] = encoded;
            ApplyCurrent();
        }

        internal static void Tick()
        {
            if (_snapshot == null) return;
            ApplyCurrent();
            if (_snapshotDirty && ModNetwork.IsHost && _snapshot.Broadcast()) _snapshotDirty = false;
        }

        internal static void TrackAppliedCallback() => _optionCount++;

        private static void ApplyCurrent()
        {
            var settings = Running;
            if (!ReferenceEquals(_appliedWorld, WorldGeneration.world) || settings == null)
            {
                Applied.Clear();
                _appliedWorld = WorldGeneration.world;
                _appliedCount = 0;
                _appliedPayload = null;
            }
            if (settings == null || _optionCount == 0) return;
            settings.TryGetValue(SaveKey, out var stored);
            string payload = stored as string;
            if (_appliedCount == _optionCount && _appliedPayload == payload) return;
            _appliedCount = _optionCount;
            _appliedPayload = payload;
            foreach (var option in Groups.SelectMany(group => group.Options).Where(option => option.Applied != null).ToArray())
            {
                var value = option.Read(settings);
                if (Applied.TryGetValue(option, out var prior) && Equals(prior, value)) continue;
                Applied[option] = value;
                option.Notify(option.Applied, value, "apply");
            }
        }

        internal static void ApplyPreset(PreRunScript menu, string preset, IReadOnlyDictionary<RunOption, object> previous = null)
        {
            if (!CanEdit(menu)) return;
            var values = new JObject();
            var changed = new List<(RunOption Option, object Value)>();
            foreach (var option in Groups.SelectMany(group => group.Options))
                if (option.Click == null)
                {
                    var value = option.DefaultFor(preset);
                    if (option.Changed != null)
                    {
                        var before = previous != null && previous.TryGetValue(option, out var prior) ? prior : option.Read(menu.runSettings);
                        if (!Equals(before, value)) changed.Add((option, value));
                    }
                    values.Add(option.Address, JToken.FromObject(value));
                }
            if (values.HasValues) menu.runSettings[SaveKey] = ModData.Encode(values);
            foreach (var (option, value) in changed) option.Notify(value);
        }

        internal static JToken Read(Dictionary<string, object> settings, string address) => ReadValues(settings)?[address];

        internal static void Write(Dictionary<string, object> settings, string address, object value)
        {
            var values = (JObject)ReadValues(settings)?.DeepClone() ?? new JObject();
            values[address] = JToken.FromObject(value);
            settings[SaveKey] = ModData.Encode(values);
        }

        private static JObject ReadValues(Dictionary<string, object> settings)
        {
            if (settings == null || !settings.TryGetValue(SaveKey, out var stored) || !(stored is string payload)) return null;
            if (payload == _lastPayload) return _lastValues;
            _lastPayload = payload;
            _lastValues = null;
            try { _lastValues = ModData.Decode(new JValue(payload)) as JObject; }
            catch (JsonException ex) { ScavLibPlugin.Log.LogWarning($"[Run settings] Ignored malformed settings: {ex.Message}"); }
            return _lastValues;
        }
    }

    public enum RunSettingsPlacement { InCategory, After, Before }

    /// <summary>A named section in the native new-run settings list.</summary>
    public sealed class RunSettingsGroup
    {
        private readonly string _owner;
        private readonly List<RunOption> _options = new List<RunOption>();
        internal string Address { get; }
        internal ModSettingText Title { get; }
        internal IReadOnlyList<RunOption> Options => _options;
        internal string NativeDivider { get; private set; }
        internal RunSettingsPlacement Placement { get; private set; }

        internal RunSettingsGroup(string address, ModSettingText title)
        {
            Address = address;
            _owner = address.Substring(0, address.IndexOf(':'));
            Title = title.Bind(_owner, $"sla.run.{Address}.title");
        }

        /// <summary>Appends this group's rows to the named original new-run category.</summary>
        public RunSettingsGroup InNativeCategory(string divider) => PlaceNextToNativeCategory(divider, RunSettingsPlacement.InCategory);

        /// <summary>Places this group before, after, or within the named original new-run category.</summary>
        public RunSettingsGroup PlaceNextToNativeCategory(string divider, RunSettingsPlacement placement)
        {
            if (string.IsNullOrWhiteSpace(divider)) throw new ArgumentException("Provide a native divider ID.", nameof(divider));
            if (!Enum.IsDefined(typeof(RunSettingsPlacement), placement)) throw new ArgumentOutOfRangeException(nameof(placement));
            NativeDivider = divider;
            Placement = placement;
            return this;
        }

        public RunSetting<bool> Toggle(string id, ModSettingText label, bool defaultValue, ModSettingText description = default) =>
            Add(id, label, description, defaultValue, ModSettingKind.Toggle, JTokenType.Boolean, _ => true);

        public RunSetting<float> Slider(string id, ModSettingText label, float defaultValue, float min, float max,
            ModSettingText description = default, Func<float, string> format = null)
        {
            if (float.IsInfinity(min) || float.IsInfinity(max) || !(min < max))
                throw new ArgumentException("Slider bounds must be finite and increasing.");
            return Add(id, label, description, defaultValue, ModSettingKind.Slider, JTokenType.Float,
                value => value >= min && value <= max, min, max, format);
        }

        public RunSetting<int> Integer(string id, ModSettingText label, int defaultValue, int min, int max,
            ModSettingText description = default)
        {
            if (min > max) throw new ArgumentException("Integer bounds must be increasing.");
            return Add(id, label, description, defaultValue, ModSettingKind.Integer, JTokenType.Integer, value => value >= min && value <= max);
        }

        public RunSetting<string> Dropdown(string id, ModSettingText label, string defaultValue, IReadOnlyList<ModSettingChoice> choices,
            ModSettingText description = default)
        {
            if (choices == null) throw new ArgumentNullException(nameof(choices));
            var copy = choices.ToArray();
            if (copy.Length == 0 || copy.Any(choice => string.IsNullOrEmpty(choice.Value) ||
                string.IsNullOrWhiteSpace(choice.Label.Fallback)) || copy.Select(choice => choice.Value).Distinct().Count() != copy.Length)
                throw new ArgumentException("Dropdown choices need unique nonempty values and labels.", nameof(choices));
            return Add(id, label, description, defaultValue, ModSettingKind.Dropdown, JTokenType.String,
                value => copy.Any(choice => choice.Value == value), choices: copy);
        }

        public RunSetting<string> Text(string id, ModSettingText label, string defaultValue, int maxLength = 256,
            ModSettingText description = default)
        {
            if (maxLength <= 0) throw new ArgumentOutOfRangeException(nameof(maxLength));
            return Add(id, label, description, defaultValue, ModSettingKind.Text, JTokenType.String,
                value => value != null && value.Length <= maxLength && value == value.Trim() &&
                    value.IndexOf('\r') < 0 && value.IndexOf('\n') < 0, maxLength: maxLength);
        }

        /// <summary>Adds a menu action. An action has no saved value.</summary>
        public void Button(string id, ModSettingText label, Action onClick, ModSettingText description = default)
        {
            if (onClick == null) throw new ArgumentNullException(nameof(onClick));
            NewOption(id, label, description).Click = onClick;
        }

        private RunSetting<T> Add<T>(string id, ModSettingText label, ModSettingText description, T defaultValue,
            ModSettingKind kind, JTokenType storageType, Func<T, bool> accepts, float min = 0, float max = 0,
            Func<float, string> format = null, ModSettingChoice[] choices = null, int maxLength = 0)
        {
            if (!accepts(defaultValue)) throw new ArgumentException($"The default for '{id}' is invalid.", nameof(defaultValue));
            var option = NewOption(id, label, description);
            option.Kind = kind;
            option.DefaultValue = defaultValue;
            option.Accepts = value => value is T typed && accepts(typed);
            option.Decode = token => RunOption.DecodeValue<T>(token, storageType);
            option.Minimum = min;
            option.Maximum = max;
            option.Format = format;
            option.MaxLength = maxLength;
            if (choices != null)
            {
                option.Choices = choices.Select(choice => new ModSettingChoice(choice.Value,
                    choice.Label.Bind(_owner, $"sla.run.{option.Address}.choice.{Uri.EscapeDataString(choice.Value)}"))).ToArray();
                option.ChoiceValues = choices.Select(choice => (object)choice.Value).ToArray();
            }
            return new RunSetting<T>(option);
        }

        private RunOption NewOption(string id, ModSettingText label, ModSettingText description)
        {
            string address = Address + "/" + ModData.Address(_owner, id).Substring(_owner.Length + 1);
            if (string.IsNullOrWhiteSpace(label.Fallback)) throw new ArgumentException("Provide a setting label.", nameof(label));
            if (_options.Any(option => option.Address == address)) throw new InvalidOperationException($"Run setting '{address}' is already registered.");
            var option = new RunOption(address, label.Bind(_owner, $"sla.run.{address}.label"),
                description.Bind(_owner, $"sla.run.{address}.description"));
            _options.Add(option);
            return option;
        }
    }

    /// <summary>A typed value for the current run, or the selected value while preparing a new run.</summary>
    public sealed class RunSetting<T>
    {
        private readonly RunOption _option;
        internal RunSetting(RunOption option) => _option = option;

        public T Value => (T)_option.Read(ModRunSettings.Current);

        /// <summary>Invokes the callback when the prospective value is changed in the new-run menu.</summary>
        public RunSetting<T> OnChanged(Action<T> changed)
        {
            if (changed == null) throw new ArgumentNullException(nameof(changed));
            _option.Changed += value => changed((T)value);
            return this;
        }

        /// <summary>Applies the value when the run becomes active and when it changes, including on joining peers.</summary>
        public RunSetting<T> OnApplied(Action<T> apply)
        {
            if (apply == null) throw new ArgumentNullException(nameof(apply));
            if (_option.Applied == null) ModRunSettings.TrackAppliedCallback();
            _option.Applied += value => apply((T)value);
            return this;
        }

        public RunSetting<T> WithPresetDefault(string preset, T value)
        {
            if (string.IsNullOrWhiteSpace(preset)) throw new ArgumentException("Provide a native preset ID.", nameof(preset));
            if (!_option.Accepts(value)) throw new ArgumentException($"Invalid value for '{_option.Address}'.", nameof(value));
            _option.Presets[preset] = value;
            return this;
        }

        /// <summary>Changes the pending value in the new-run menu. A running save and a joining client are read-only.</summary>
        public bool TrySetForNewRun(T value)
        {
            var menu = PreRunScript.instance;
            if (!_option.TrySet(menu, value)) return false;
            menu.UpdateAllSettingDisplays();
            return true;
        }

        /// <summary>Changes the current run on the host or in single-player. The next native save includes the value.</summary>
        public bool TrySetForCurrentRun(T value) => ModRunSettings.TrySet(_option, value);
    }

    internal sealed class RunOption
    {
        internal readonly string Address;
        internal readonly ModSettingText Label;
        internal readonly ModSettingText Description;
        internal readonly Dictionary<string, object> Presets = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        internal ModSettingKind Kind;
        internal object DefaultValue;
        internal Func<object, bool> Accepts;
        internal Func<JToken, object> Decode;
        internal Action Click;
        internal Action<object> Changed;
        internal Action<object> Applied;
        internal float Minimum;
        internal float Maximum;
        internal Func<float, string> Format;
        internal int MaxLength;
        internal ModSettingChoice[] Choices;
        internal object[] ChoiceValues;

        internal RunOption(string address, ModSettingText label, ModSettingText description)
        {
            Address = address;
            Label = label;
            Description = description;
        }

        internal object DefaultFor(string preset) => Presets.TryGetValue(preset, out var value) ? value : DefaultValue;

        internal object Read(Dictionary<string, object> settings)
        {
            var value = Decode(ModRunSettings.Read(settings, Address));
            return Accepts(value) ? value : DefaultValue;
        }

        internal bool TrySet(PreRunScript menu, object value)
        {
            if (!ModRunSettings.CanEdit(menu) || !Accepts(value)) return false;
            if (!Equals(Read(menu.runSettings), value))
            {
                ModRunSettings.Write(menu.runSettings, Address, value);
                menu.currentPreset = 6;
                Notify(value);
            }
            return true;
        }

        internal void Notify(object value) => Notify(Changed, value, "change");

        internal void Notify(Action<object> callbacks, object value, string operation)
        {
            if (callbacks == null) return;
            foreach (Action<object> handler in callbacks.GetInvocationList())
                try { handler(value); }
                catch (Exception ex) { ScavLibPlugin.Log.LogError($"[Run settings] '{Address}' {operation} callback failed: {ex}"); }
        }

        internal static object DecodeValue<T>(JToken token, JTokenType type)
        {
            if (token == null || (token.Type != type && (type != JTokenType.Float || token.Type != JTokenType.Integer))) return null;
            try { return token.ToObject<T>(); }
            catch (Exception ex) when (ex is JsonException || ex is OverflowException || ex is FormatException) { return null; }
        }
    }
}
