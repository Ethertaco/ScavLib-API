using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using ScavLib.item;

namespace ScavLib.save
{
    /// <summary>Stores values on a particular item instance.</summary>
    /// <remarks>Use this API on the game thread and prefix keys with your mod GUID.</remarks>
    public static class ItemSaveData
    {
        private static readonly ConditionalWeakTable<Item, Dictionary<string, string>> Values =
            new ConditionalWeakTable<Item, Dictionary<string, string>>();
        private static readonly JsonSerializerSettings TypedJson = new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None };

        /// <summary>Returns the saved value, or null if the key is absent.</summary>
        public static string Get(Item item, string key)
        {
            Validate(item, key);
            return Values.TryGetValue(item, out var data) && data.TryGetValue(key, out var value) ? value : null;
        }

        /// <summary>Sets a value on this instance. The next normal game save persists it.</summary>
        public static void Set(Item item, string key, string value)
        {
            Validate(item, key);
            if (value == null) throw new ArgumentNullException(nameof(value));
            Values.GetOrCreateValue(item)[key] = value;
        }

        /// <summary>Removes a key from this instance.</summary>
        public static bool Remove(Item item, string key)
        {
            Validate(item, key);
            return Values.TryGetValue(item, out var data) && data.Remove(key);
        }

        /// <summary>Reads an instance override or the definition's typed default.</summary>
        public static bool TryGet<T>(Item item, string owner, string key, out T value)
        {
            string address = TypedKey(owner, key);
            if (TryDecode(Get(item, address), out value)) return true;
            return CustomItemRegistry.TryGetRuntime(item.id, out var definition) && definition.InstanceDefaults != null &&
                definition.InstanceDefaults.TryGetValue(address, out var initial) && TryDecode(initial, out value);
        }

        /// <summary>Sets a typed override with the same lifetime as the native item's save record.</summary>
        public static void Set<T>(Item item, string owner, string key, T value) => Set(item, TypedKey(owner, key), Encode(value));

        /// <summary>Removes the override so future reads use the definition's default.</summary>
        public static bool Remove(Item item, string owner, string key) => Remove(item, TypedKey(owner, key));

        internal static string TypedKey(string owner, string key) => "typed/" + ModData.Address(owner, key);
        internal static string Encode<T>(T value) => JsonConvert.SerializeObject(value, Formatting.None, TypedJson);

        private static bool TryDecode<T>(string json, out T value)
        {
            value = default;
            if (json == null) return false;
            try { value = JsonConvert.DeserializeObject<T>(json, TypedJson); return true; }
            catch (JsonException) { return false; }
        }

        internal static Dictionary<string, string> Capture(Item item) =>
            Values.TryGetValue(item, out var data) && data.Count > 0 ? data : null;

        internal static void Apply(Item item, Dictionary<string, string> data)
        {
            var live = Values.GetOrCreateValue(item);
            foreach (var entry in data)
                live[entry.Key] = entry.Value;
        }

        private static void Validate(Item item, string key)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("A save key is required.", nameof(key));
        }
    }
}
