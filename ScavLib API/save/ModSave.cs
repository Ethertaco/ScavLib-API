using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScavLib.compat.casmp;
using Object = UnityEngine.Object;

namespace ScavLib.save
{
    public enum ModSaveScope { World, Player, Limb, Item, Global }

    /// <summary>An item location in the native saved inventory, including an optional container entry.</summary>
    public readonly struct ModSavedItemLocation
    {
        public int? InventorySlot { get; }
        public string WearSlot { get; }
        public int? ContainerIndex { get; }
        public string Key { get; }

        private ModSavedItemLocation(SavedItem item, int? index, string root)
        {
            InventorySlot = item.slot >= 0 ? item.slot : (int?)null;
            WearSlot = item.slot < 0 ? item.wearSlot : null;
            ContainerIndex = index;
            Key = index.HasValue ? root + "/item/" + index.Value.ToString(CultureInfo.InvariantCulture) : root;
        }

        internal static ModSavedItemLocation?[] Read(SavedItem[] items)
        {
            if (items == null) return Array.Empty<ModSavedItemLocation?>();
            var locations = new ModSavedItemLocation?[items.Length];
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < items.Length; i++)
            {
                var item = items[i];
                if (item == null) continue;
                string root = item.slot >= 0 ? "slot/" + item.slot.ToString(CultureInfo.InvariantCulture) :
                    string.IsNullOrEmpty(item.wearSlot) ? null : "wear/" + Uri.EscapeDataString(item.wearSlot);
                if (root == null) continue;
                bool child = counts.TryGetValue(root, out int index);
                locations[i] = new ModSavedItemLocation(item, child ? index : (int?)null, root);
                counts[root] = child ? index + 1 : 0;
            }
            return locations;
        }
    }

    /// <summary>The native objects associated with one provider call.</summary>
    public readonly struct ModSaveContext
    {
        public WorldGeneration World { get; }
        public Body Player { get; }
        public Limb Limb { get; }
        public Item Item { get; }
        public int LimbIndex { get; }
        public ModSavedItemLocation? ItemLocation { get; }
        private readonly ModSave.RestoreWork _restore;

        internal ModSaveContext(WorldGeneration world, Body player = null, Limb limb = null, Item item = null, int limbIndex = -1,
            ModSavedItemLocation? itemLocation = null, ModSave.RestoreWork restore = null)
        {
            World = world;
            Player = player;
            Limb = limb;
            Item = item;
            LimbIndex = limbIndex;
            ItemLocation = itemLocation;
            _restore = restore;
        }

        internal ModSaveContext WithRestore(ModSave.RestoreWork work) =>
            new ModSaveContext(World, Player, Limb, Item, LimbIndex, ItemLocation, work);

        /// <summary>Queues work from a restore callback until the native world and loaded objects are ready.</summary>
        public void Defer(Action action)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            if (_restore == null || !_restore.Open) throw new InvalidOperationException("Defer requires an active save restore callback.");
            _restore.Actions.Add(action);
        }
    }

    /// <summary>Stores versioned mod data with the game's own run, character and item records.</summary>
    public static class ModSave
    {
        private static readonly Dictionary<(ModSaveScope Scope, string Address), Provider> Providers =
            new Dictionary<(ModSaveScope, string), Provider>();
        private static readonly ConditionalWeakTable<Object, JObject> Retained = new ConditionalWeakTable<Object, JObject>();
        private static readonly ConditionalWeakTable<WorldGeneration, GlobalSave> Globals =
            new ConditionalWeakTable<WorldGeneration, GlobalSave>();
        private static readonly ConditionalWeakTable<WorldGeneration, Queue<(string Address, Action Action)>> Deferred =
            new ConditionalWeakTable<WorldGeneration, Queue<(string, Action)>>();
        private static ConditionalWeakTable<Dictionary<string, string>, JObject> _reconnects =
            new ConditionalWeakTable<Dictionary<string, string>, JObject>();
        private static LoadFrame _load;

        /// <summary>
        /// Register once on the game thread before entering a run. Return null to omit the value. Restore receives the stored
        /// version after native loading. Global providers belong to the current run, across all layers.
        /// They also receive version zero and a null value to initialize defaults when no usable
        /// record exists. Other scopes restore only matching saved records.
        /// Together saves are captured and restored on the host.
        /// </summary>
        public static void Register(string owner, string key, ModSaveScope scope, int version,
            Func<ModSaveContext, JToken> capture, Action<ModSaveContext, int, JToken> restore)
        {
            if (!Enum.IsDefined(typeof(ModSaveScope), scope)) throw new ArgumentOutOfRangeException(nameof(scope));
            if (version < 1) throw new ArgumentOutOfRangeException(nameof(version));
            if (capture == null) throw new ArgumentNullException(nameof(capture));
            if (restore == null) throw new ArgumentNullException(nameof(restore));
            var identity = (scope, ModData.Address(owner, key));
            if (Providers.ContainsKey(identity))
                throw new InvalidOperationException($"Save provider '{identity.Item2}' is already registered for {scope}.");
            Providers.Add(identity, new Provider(version, capture, restore));
        }

        internal static JObject Capture(Body player, List<Item> items, SavedItem[] nativeItems, bool worldFile)
        {
            if (TogetherSession.IsRemoteClient) return null;
            var world = WorldGeneration.world;
            var data = CapturePlayer(player, world);
            if (worldFile)
                WriteRunSections(data, CaptureWorld(world), CaptureGlobal(world));
            var itemData = new JObject();
            var locations = ModSavedItemLocation.Read(nativeItems);
            for (int i = 0; i < items.Count; i++)
            {
                Item item = items[i];
                var location = i < locations.Length && string.Equals(nativeItems[i]?.id, item.id, StringComparison.Ordinal) ? locations[i] : null;
                var values = CaptureTarget(item, ModSaveScope.Item, new ModSaveContext(world, player, item: item, itemLocation: location));
                if (values != null) itemData[IndexKey(i)] = new JObject { ["id"] = item.id, ["data"] = values };
            }
            if (itemData.HasValues) data["items"] = itemData;
            return data.HasValues ? data : null;
        }

        internal static void WriteRunSections(JObject data, JObject world, JObject global)
        {
            if (world != null) data["world"] = world;
            if (global != null) data["global"] = global;
        }

        internal static JObject CaptureWorld(WorldGeneration world) =>
            CaptureTarget(world, ModSaveScope.World, new ModSaveContext(world));

        internal static JObject CaptureGlobal(WorldGeneration world)
        {
            if (!world || TogetherSession.IsRemoteClient || !Globals.TryGetValue(world, out var global) || !global.Initialized)
                return null;
            global.Data = CaptureProviders(ModSaveScope.Global, new ModSaveContext(world), global.Data, global.Unreadable);
            return global.Data.HasValues ? (JObject)global.Data.DeepClone() : null;
        }

        internal static void StageGlobal(WorldGeneration world, JObject document)
        {
            if (!world || TogetherSession.IsRemoteClient) return;
            var global = Globals.GetValue(world, _ => new GlobalSave());
            if (global.Initialized) return;
            var data = document?["global"];
            if (data is JObject records) global.Data = (JObject)records.DeepClone();
            else if (data != null) ScavLibPlugin.Log.LogWarning("[ScavLib] The global mod save section is not an object.");
        }

        internal static void InitializeGlobal(WorldGeneration world)
        {
            if (!world || TogetherSession.IsRemoteClient) return;
            var global = Globals.GetValue(world, _ => new GlobalSave());
            if (global.Initialized) return;
            global.Initialized = true;
            var context = new ModSaveContext(world);
            foreach (var entry in Providers.Where(entry => entry.Key.Scope == ModSaveScope.Global).ToArray())
            {
                string address = entry.Key.Address;
                var provider = entry.Value;
                var saved = global.Data[address];
                if (saved != null)
                {
                    if (!TryReadProvider(saved, out int version, out var value) || version > provider.Version)
                        ScavLibPlugin.Log.LogWarning($"[ScavLib] Save provider '{address}' (Global) has an invalid or newer record.");
                    else if (RestoreProvider(ModSaveScope.Global, address, provider, context, version, value)) continue;
                    global.Unreadable.Add(address);
                }
                RestoreProvider(ModSaveScope.Global, address, provider, context, 0, null);
            }
        }

        private static JObject CapturePlayer(Body player, WorldGeneration world)
        {
            var data = new JObject();
            if (!player) return data;
            var bodyData = CaptureTarget(player, ModSaveScope.Player, new ModSaveContext(world, player));
            if (bodyData != null) data["player"] = bodyData;
            var limbs = new JObject();
            for (int i = 0; i < player.limbs.Length; i++)
            {
                var limb = player.limbs[i];
                var limbData = CaptureTarget(limb, ModSaveScope.Limb, new ModSaveContext(world, player, limb, limbIndex: i));
                if (limbData != null) limbs[IndexKey(i)] = limbData;
            }
            if (limbs.HasValues) data["limbs"] = limbs;
            return data;
        }

        private static JObject CaptureTarget(Object target, ModSaveScope scope, ModSaveContext context)
        {
            if (!target) return null;
            Retained.TryGetValue(target, out var saved);
            var data = CaptureProviders(scope, context, saved);
            if (data == null) return null;
            Remember(target, data);
            return data.HasValues ? data : null;
        }

        private static JObject CaptureProviders(ModSaveScope scope, ModSaveContext context, JObject saved,
            HashSet<string> unreadable = null)
        {
            var applicable = Providers.Where(entry => entry.Key.Scope == scope).ToArray();
            if (saved == null && applicable.Length == 0) return null;
            var data = saved != null ? (JObject)saved.DeepClone() : new JObject();
            foreach (var entry in applicable)
            {
                var provider = entry.Value;
                string address = entry.Key.Address;
                if (unreadable?.Contains(address) == true) continue;
                try
                {
                    var value = provider.Capture(context);
                    if (value == null) data.Remove(address);
                    else
                    {
                        var record = new JObject { ["version"] = provider.Version, ["value"] = value.DeepClone() };
                        if (scope == ModSaveScope.Global)
                        {
                            // Check the actual wire shape and depth before combining independent providers.
                            var document = new JObject { ["global"] = new JObject { [address] = record } };
                            record = (JObject)ModData.Decode(new JValue(ModData.Encode(document)))["global"][address];
                        }
                        data[address] = record;
                    }
                }
                catch (Exception ex)
                {
                    ScavLibPlugin.Log.LogError($"[ScavLib] Save provider '{address}' ({scope}) capture failed: {ex}");
                }
            }
            return data;
        }

        internal static JObject ReadDocument(JToken token)
        {
            try { return ModData.Decode(token) as JObject; }
            catch (JsonException ex)
            {
                ScavLibPlugin.Log.LogWarning($"[ScavLib] Could not read mod save data: {ex.Message}");
                return null;
            }
        }

        internal static void RestoreWorld(WorldGeneration world, JObject data) =>
            RestoreTarget(world, ModSaveScope.World, new ModSaveContext(world), data?["world"] as JObject);

        private static void RestorePlayer(WorldGeneration world, Body player, JObject data)
        {
            if (!player) return;
            RestoreTarget(player, ModSaveScope.Player, new ModSaveContext(world, player), data?["player"] as JObject);
            if (!(data?["limbs"] is JObject limbs)) return;
            for (int i = 0; i < player.limbs.Length; i++)
            {
                var limb = player.limbs[i];
                RestoreTarget(limb, ModSaveScope.Limb, new ModSaveContext(world, player, limb, limbIndex: i),
                    limbs[IndexKey(i)] as JObject);
            }
        }

        private static void RestoreTarget(Object target, ModSaveScope scope, ModSaveContext context, JObject data)
        {
            if (!target || data == null || !data.HasValues) return;
            Remember(target, data);
            foreach (var entry in data.Properties())
            {
                if (!Providers.TryGetValue((scope, entry.Name), out var provider) ||
                    !TryReadProvider(entry.Value, out int version, out var value)) continue;
                RestoreProvider(scope, entry.Name, provider, context, version, value);
            }
        }

        private static bool TryReadProvider(JToken record, out int version, out JToken value)
        {
            var entry = record as JObject;
            value = entry?["value"];
            version = 0;
            return value != null && entry["version"]?.Type == JTokenType.Integer &&
                int.TryParse(entry["version"].ToString(), out version) && version >= 1;
        }

        private static bool RestoreProvider(ModSaveScope scope, string address, Provider provider,
            ModSaveContext context, int version, JToken value)
        {
            var work = new RestoreWork();
            try
            {
                provider.Restore(context.WithRestore(work), version, value?.DeepClone());
                if (work.Actions.Count != 0 && context.World)
                {
                    var queue = Deferred.GetOrCreateValue(context.World);
                    foreach (var action in work.Actions) queue.Enqueue((address, action));
                }
                return true;
            }
            catch (Exception ex)
            {
                ScavLibPlugin.Log.LogError($"[ScavLib] Save provider '{address}' ({scope}) restore failed: {ex}");
                return false;
            }
            finally { work.Open = false; }
        }

        internal static void Tick()
        {
            var world = WorldGeneration.world;
            if (!world || !world.worldExists || world.generatingWorld || TogetherSession.IsRemoteClient ||
                !Deferred.TryGetValue(world, out var actions)) return;
            for (int i = actions.Count; i > 0 && WorldGeneration.world == world && world && !world.generatingWorld; i--)
            {
                var (address, action) = actions.Dequeue();
                try { action(); }
                catch (Exception ex) { ScavLibPlugin.Log.LogError($"[ScavLib] Deferred save provider '{address}' failed: {ex}"); }
            }
        }

        internal sealed class RestoreWork
        {
            internal bool Open = true;
            internal readonly List<Action> Actions = new List<Action>();
        }

        private static void Remember(Object target, JObject data)
        {
            Retained.Remove(target);
            if (data.HasValues) Retained.Add(target, (JObject)data.DeepClone());
        }

        internal static void RememberReconnect(Body player, Dictionary<string, string> identity)
        {
            var data = CapturePlayer(player, WorldGeneration.world);
            if (!data.HasValues) return;
            _reconnects.Remove(identity);
            _reconnects.Add(identity, data);
        }

        internal static void RestoreReconnect(Body player, Dictionary<string, string> identity)
        {
            if (_reconnects.TryGetValue(identity, out var data)) RestorePlayer(WorldGeneration.world, player, data);
        }

        internal static void ResetReconnects() => _reconnects = new ConditionalWeakTable<Dictionary<string, string>, JObject>();

        internal static LoadFrame BeginLoad() => _load = new LoadFrame(_load);

        internal static void StageLoad(SavedItem[] items, Body player, JToken token) =>
            _load?.Stage(items, player, ReadDocument(token));

        internal static void BindItem(SavedItem record, Item item) => _load?.Bind(record, item);

        private static string IndexKey(int index) => index.ToString(CultureInfo.InvariantCulture);

        internal sealed class LoadFrame
        {
            private readonly LoadFrame _previous;
            private readonly Dictionary<SavedItem, (JObject Data, ModSavedItemLocation? Location)> _pending =
                new Dictionary<SavedItem, (JObject, ModSavedItemLocation?)>();
            private readonly List<(Item Item, JObject Data, ModSavedItemLocation? Location)> _bound =
                new List<(Item, JObject, ModSavedItemLocation?)>();
            private Body _player;
            private JObject _data;

            internal LoadFrame(LoadFrame previous) => _previous = previous;

            internal void Stage(SavedItem[] items, Body player, JObject data)
            {
                if (TogetherSession.IsRemoteClient) return;
                _data = data;
                _player = player;
                if (!(data?["items"] is JObject records)) return;
                var locations = ModSavedItemLocation.Read(items);
                for (int i = 0; i < items.Length; i++)
                {
                    if (items[i] == null || !(records[IndexKey(i)] is JObject record) ||
                        record["id"]?.Type != JTokenType.String || (string)record["id"] != items[i].id ||
                        !(record["data"] is JObject values)) continue;
                    _pending[items[i]] = (values, locations[i]);
                }
            }

            internal void Bind(SavedItem record, Item item)
            {
                if (!item || record == null || item.id != record.id || !_pending.TryGetValue(record, out var values)) return;
                _pending.Remove(record);
                _bound.Add((item, values.Data, values.Location));
            }

            internal void End(bool success)
            {
                _load = _previous;
                if (!success || _data == null) return;
                var world = WorldGeneration.world;
                if (!TogetherSession.IsRunning)
                {
                    StageGlobal(world, _data);
                    RestoreWorld(world, _data);
                }
                RestorePlayer(world, _player, _data);
                foreach (var item in _bound)
                    RestoreTarget(item.Item, ModSaveScope.Item, new ModSaveContext(world, _player, item: item.Item, itemLocation: item.Location), item.Data);
            }
        }

        private sealed class GlobalSave
        {
            internal JObject Data = new JObject();
            internal readonly HashSet<string> Unreadable = new HashSet<string>(StringComparer.Ordinal);
            internal bool Initialized;
        }

        private sealed class Provider
        {
            internal readonly int Version;
            internal readonly Func<ModSaveContext, JToken> Capture;
            internal readonly Action<ModSaveContext, int, JToken> Restore;

            internal Provider(int version, Func<ModSaveContext, JToken> capture, Action<ModSaveContext, int, JToken> restore)
            {
                Version = version;
                Capture = capture;
                Restore = restore;
            }
        }
    }
}
