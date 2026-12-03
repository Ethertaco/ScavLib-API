using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using Newtonsoft.Json.Linq;
using ScavLib.network;
using UnityEngine;

namespace ScavLib.config
{
    /// <summary>A setting with a session-only host value. The bound ConfigEntry stores the local preference.</summary>
    public sealed class RoomSetting<T>
    {
        private readonly RoomSettingBinding _binding;
        internal RoomSetting(RoomSettingBinding binding) => _binding = binding;

        public T Value => (T)_binding.Value;
        public bool IsUsingHostValue => _binding.HasHostValue;
        public event Action Changed
        {
            add => _binding.Changed += value;
            remove => _binding.Changed -= value;
        }
    }

    internal static class RoomSettings
    {
        private const string Owner = "com.kanisuko.scavlib";
        private const int WireVersion = 1;
        private static readonly Dictionary<string, RoomSettingBinding> ByAddress =
            new Dictionary<string, RoomSettingBinding>(StringComparer.Ordinal);
        private static readonly Dictionary<ConfigEntryBase, RoomSettingBinding> ByEntry =
            new Dictionary<ConfigEntryBase, RoomSettingBinding>();
        private static readonly HashSet<ConfigFile> Observed = new HashSet<ConfigFile>();
        private static ModSnapshot _snapshot;
        private static volatile bool _dirty;
        private static float _nextBroadcast;

        internal static RoomSettingBinding Find(ConfigEntryBase entry) => ByEntry.TryGetValue(entry, out var value) ? value : null;

        internal static RoomSetting<T> Register<T>(string owner, ConfigEntry<T> entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            var type = entry.SettingType;
            if (type != typeof(bool) && type != typeof(int) && type != typeof(float) && type != typeof(string) && !type.IsEnum)
                throw new ArgumentException($"Room settings cannot serialize '{type.FullName}'.", nameof(entry));

            string address = ModData.Address(owner, "config") + "/" + Uri.EscapeDataString(entry.Definition.Section) +
                "/" + Uri.EscapeDataString(entry.Definition.Key);
            if (ByAddress.ContainsKey(address) || ByEntry.ContainsKey(entry))
                throw new InvalidOperationException($"Room setting '{address}' is already registered.");

            if (_snapshot == null) _snapshot = ModNetwork.RegisterSnapshot(Owner, "room-settings", WireVersion, Capture, Apply);
            var binding = new RoomSettingBinding(address, entry);
            ByAddress.Add(address, binding);
            ByEntry.Add(entry, binding);
            if (Observed.Add(entry.ConfigFile)) entry.ConfigFile.SettingChanged += OnLocalChange;
            _dirty = true;
            return new RoomSetting<T>(binding);
        }

        private static void OnLocalChange(object sender, SettingChangedEventArgs args)
        {
            if (!ByEntry.TryGetValue(args.ChangedSetting, out var binding)) return;
            _dirty = true;
            if (!binding.HasHostValue) binding.Notify();
        }

        private static JToken Capture()
        {
            var values = new JObject();
            foreach (var binding in ByAddress.Values)
                if (binding.Capture() is JObject entry) values.Add(binding.Address, entry);
            return values;
        }

        private static void Apply(int version, JToken payload)
        {
            if (version != WireVersion || !(payload is JObject values) || !ModNetwork.IsClient) return;
            foreach (var binding in ByAddress.Values.ToArray()) binding.SetHostValue(binding.Read(values[binding.Address]));
        }

        internal static void Tick()
        {
            if (!_dirty || !ModNetwork.IsHost || Time.unscaledTime < _nextBroadcast) return;
            _nextBroadcast = Time.unscaledTime + .25f;
            _dirty = false;
            if (!_snapshot.Broadcast()) _dirty = true;
        }

        internal static void Reset()
        {
            _dirty = ByAddress.Count != 0;
            _nextBroadcast = 0f;
            foreach (var binding in ByAddress.Values.ToArray())
                if (binding.HasHostValue) binding.SetHostValue(null);
        }
    }

    internal sealed class RoomSettingBinding
    {
        internal readonly string Address;
        private readonly ConfigEntryBase _entry;
        private object _hostValue;

        internal bool HasHostValue => _hostValue != null;
        internal object Value => _hostValue ?? _entry.BoxedValue;
        internal event Action Changed;

        internal RoomSettingBinding(string address, ConfigEntryBase entry)
        {
            Address = address;
            _entry = entry;
        }

        internal JObject Capture()
        {
            var value = _entry.BoxedValue;
            if (!Accepts(value)) return null;
            var type = _entry.SettingType;
            return new JObject
            {
                ["type"] = type.FullName,
                ["value"] = TomlTypeConverter.ConvertToString(value, type)
            };
        }

        internal object Read(JToken record)
        {
            if (!(record is JObject fields) || fields["type"]?.Type != JTokenType.String ||
                !string.Equals((string)fields["type"], _entry.SettingType.FullName, StringComparison.Ordinal) ||
                fields["value"]?.Type != JTokenType.String) return null;
            try
            {
                object value = TomlTypeConverter.ConvertToValue((string)fields["value"], _entry.SettingType);
                return Accepts(value) ? value : null;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is FormatException || ex is OverflowException)
            {
                return null;
            }
        }

        private bool Accepts(object value)
        {
            if (value == null || !_entry.SettingType.IsInstanceOfType(value) ||
                (value is float number && (float.IsNaN(number) || float.IsInfinity(number)))) return false;
            return ModSettings.FindRow(_entry)?.Accepts(value) ?? _entry.Description.AcceptableValues?.IsValid(value) != false;
        }

        internal void SetHostValue(object value)
        {
            if (Equals(_hostValue, value)) return;
            _hostValue = value;
            Notify();
        }

        internal void Notify()
        {
            if (Changed == null) return;
            foreach (Action callback in Changed.GetInvocationList())
            {
                try { callback(); }
                catch (Exception ex) { ScavLibPlugin.Log.LogError($"[ScavLib] Room setting '{Address}' change callback failed: {ex}"); }
            }
        }
    }
}
