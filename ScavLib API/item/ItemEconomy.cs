using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ScavLib.compat.casmp;
using ScavLib.network;
using ScavLib.save;
using ScavLib.world;
using UnityEngine;

namespace ScavLib.item
{
    internal static class ItemEconomy
    {
        private const string Owner = "com.kanisuko.scavlib";
        private const string LootSeedKey = "loot-roll-seed";
        private static readonly SortedDictionary<string, ItemDistribution> Rules =
            new SortedDictionary<string, ItemDistribution>(StringComparer.Ordinal);
        private static readonly SortedDictionary<string, TraderStockPool> Pools =
            new SortedDictionary<string, TraderStockPool>(StringComparer.Ordinal);
        private static readonly Dictionary<TraderScript, TraderStockState> Traders = new Dictionary<TraderScript, TraderStockState>();
        private static readonly ConditionalWeakTable<WorldGeneration, LootSeed> LootSeeds =
            new ConditionalWeakTable<WorldGeneration, LootSeed>();
        private static readonly System.Reflection.FieldInfo Untradeable = AccessTools.Field(typeof(ItemInfo), "untradeable");
        private static PoolFrame _active;
        private static ModSnapshot _lootSeedSnapshot;
        private static WorldGeneration _scatteredWorld;
        private static WorldGeneration _replicaWorld;
        private static int _scatteredDepth;
        private static float _nextTick;
        private static bool _hasStock;
        private static bool Authority => !TogetherSession.IsRemoteClient &&
            (!_replicaWorld || WorldGeneration.world != _replicaWorld);
        internal static bool HasScopedLootPool => _active != null;

        internal static void Initialize()
        {
            ModSave.Register(Owner, LootSeedKey, ModSaveScope.Global, 1,
                context => LootSeeds.TryGetValue(context.World, out var seed) ? new JValue(seed.Value) : null,
                (context, version, value) => RestoreLootSeed(context.World, version, value));
        }

        internal static bool Contains(string id) => Rules.ContainsKey(id);
        internal static bool TryGetRule(string id, out ItemDistribution rule) => Rules.TryGetValue(id, out rule);

        internal static void RemoveRoomRule(ItemDistribution rule)
        {
            if (Rules.TryGetValue(rule.Id, out var current) && ReferenceEquals(current, rule)) Rules.Remove(rule.Id);
        }

        internal static string Register(ItemDistribution rule)
        {
            if (Rules.ContainsKey(rule.Id)) return $"id: '{rule.Id}' is already registered.";
            Rules.Add(rule.Id, rule);
            if (_lootSeedSnapshot == null && rule.Loot.Any(entry => entry.Weight != (int)entry.Weight))
                _lootSeedSnapshot = ModNetwork.RegisterSnapshot(Owner, LootSeedKey, 1,
                    () => new JValue(CurrentLootSeed()), (version, value) =>
                    {
                        if (ModNetwork.IsClient) RestoreLootSeed(WorldGeneration.world, version, value);
                    });
            if (rule.Stock.Length > 0) EnableStock();
            return null;
        }

        internal static bool RegisterPool(string id, TraderStockPool pool)
        {
            if (Pools.ContainsKey(id)) return false;
            Pools.Add(id, pool);
            EnableStock();
            return true;
        }

        private static void EnableStock()
        {
            if (_hasStock) return;
            _hasStock = true;
            var world = WorldGeneration.world;
            if (world && world.worldExists && Authority)
                foreach (var trader in UnityEngine.Object.FindObjectsOfType<TraderScript>())
                    if (trader.items != null) Traders[trader] = new TraderStockState(trader.items);
        }

        internal static bool TryItem(string id, out ItemInfo info)
        {
            info = null;
            return id != null && Item.GlobalItems != null && Item.GlobalItems.TryGetValue(id, out info) && info != null;
        }

        internal static bool CanTrade(ItemInfo item) => !(Untradeable?.GetValue(item) is bool blocked && blocked);

        internal static IReadOnlyList<string> GetPoolEntries(string category, int depth, string source)
        {
            var native = BasePool;
            var comparer = native?.Comparer ?? StringComparer.Ordinal;
            var pool = native != null && category != null && native.TryGetValue(category, out var entries)
                ? new List<string>(entries) : new List<string>();
            foreach (var ticket in Tickets(depth, source, IsTrader(source)))
                if (comparer.Equals(ticket.Category, category)) AddTickets(pool, ticket.Item, ticket.Count);
            return pool;
        }

        internal static PoolFrame OpenLootPool(string source)
        {
            if (Rules.Count == 0 || !Authority || ItemLootPool.pool == null) return null;
            var previous = ItemLootPool.pool;
            var baseline = BasePool;
            int depth = WorldGeneration.world ? WorldGeneration.world.biomeDepth : 0;
            var tickets = Tickets(depth, source, IsTrader(source)).ToArray();
            if (tickets.Length == 0 && _active == null) return null;
            var scoped = new Dictionary<string, List<string>>(baseline, baseline.Comparer);
            foreach (var group in tickets.Where(ticket => ticket.Count > 0).GroupBy(entry => entry.Category, baseline.Comparer))
            {
                var pool = baseline.TryGetValue(group.Key, out var entries) ? new List<string>(entries) : new List<string>();
                foreach (var ticket in group) AddTickets(pool, ticket.Item, ticket.Count);
                scoped[group.Key] = pool;
            }
            var frame = new PoolFrame(previous, baseline, scoped, _active);
            ItemLootPool.pool = scoped;
            _active = frame;
            return frame;
        }

        private static bool IsTrader(string source) => string.Equals(source, "trader", StringComparison.OrdinalIgnoreCase);

        private static IEnumerable<(string Category, string Item, int Count)> Tickets(int depth, string source, bool forTrader)
        {
            int? seed = _lootSeedSnapshot != null ? CurrentLootSeed() : null;
            foreach (var rule in Rules.Values)
            {
                if (!rule.MatchesLayer(depth) || !TryItem(rule.ItemId, out var item)) continue;
                if (forTrader && (!CanTrade(item) || item.value <= 0)) continue;
                for (int i = 0; i < rule.Loot.Length; i++)
                {
                    var entry = rule.Loot[i];
                    if ((!forTrader || entry.Sources.Length > 0) && entry.MatchesSource(source))
                        yield return (entry.Category, rule.ItemId, CountTickets(entry.Weight, seed, depth, rule.Id, i));
                }
            }
        }

        private static int? CurrentLootSeed()
        {
            var world = WorldGeneration.world;
            if (!world) return null;
            if (Authority) return LootSeeds.GetValue(world, _ => new LootSeed(Guid.NewGuid().GetHashCode())).Value;
            return TogetherSession.IsRemoteClient && LootSeeds.TryGetValue(world, out var seed) ? (int?)seed.Value : null;
        }

        private static void RestoreLootSeed(WorldGeneration world, int version, JToken value)
        {
            if (!world || version != 1 || !WorldLiquidRuntime.Integer(value, out long number) ||
                number < int.MinValue || number > int.MaxValue) return;
            LootSeeds.GetValue(world, _ => new LootSeed(0)).Value = (int)number;
        }

        private static int CountTickets(float weight, int? seed, int depth, string ruleId, int entry)
        {
            int whole = (int)weight;
            if (weight == whole || !seed.HasValue) return whole;
            // Mix the saved seed with the declaration and depth without advancing Unity's random state.
            uint hash;
            unchecked
            {
                hash = 2166136261u ^ (uint)seed.Value;
                foreach (char symbol in ruleId) hash = (hash ^ symbol) * 16777619u;
                hash = (hash ^ (uint)depth) * 16777619u;
                hash = (hash ^ (uint)entry) * 16777619u;
                hash = (hash ^ (hash >> 16)) * 0x85ebca6bu;
                hash = (hash ^ (hash >> 13)) * 0xc2b2ae35u;
                hash ^= hash >> 16;
            }
            return hash / 4294967296d < weight - whole ? whole + 1 : whole;
        }

        private sealed class LootSeed
        {
            internal int Value;
            internal LootSeed(int value) { Value = value; }
        }

        private static void AddTickets(List<string> list, string item, int count)
        {
            for (int i = 0; i < count; i++) list.Add(item);
        }

        internal static int RollTickets(float weight)
        {
            int whole = (int)weight;
            return weight > whole && UnityEngine.Random.value < weight - whole ? whole + 1 : whole;
        }

        private static Dictionary<string, List<string>> BasePool =>
            _active != null && ReferenceEquals(ItemLootPool.pool, _active.Scoped) ? _active.Base : ItemLootPool.pool;

        internal sealed class PoolFrame
        {
            private readonly Dictionary<string, List<string>> _previous;
            private readonly PoolFrame _outer;
            internal readonly Dictionary<string, List<string>> Base;
            internal readonly Dictionary<string, List<string>> Scoped;

            internal PoolFrame(Dictionary<string, List<string>> previous, Dictionary<string, List<string>> baseline,
                Dictionary<string, List<string>> scoped, PoolFrame outer)
            { _previous = previous; Base = baseline; Scoped = scoped; _outer = outer; }

            internal void Close()
            {
                if (ReferenceEquals(ItemLootPool.pool, Scoped)) ItemLootPool.pool = _previous;
                _active = _outer;
            }
        }

        internal static void StartStock(TraderScript trader)
        {
            if (!_hasStock || !Authority || trader.items == null) return;
            bool reset = Traders.ContainsKey(trader);
            var state = new TraderStockState(trader.items);
            Traders[trader] = state;
            if (UpdateStock(trader, state, force: true) > 0 && reset) RefreshTrader(trader);
        }

        internal static int Refill(TraderScript trader)
        {
            if (!_hasStock || !Authority || !trader || trader.items == null || !CanStock(trader)) return 0;
            if (!Traders.TryGetValue(trader, out var state) || !ReferenceEquals(state.Inventory, trader.items))
            {
                state = new TraderStockState(trader.items);
                Traders[trader] = state;
            }
            int added = UpdateStock(trader, state, force: true);
            if (added > 0) RefreshTrader(trader);
            return added;
        }

        private static bool CanStock(TraderScript trader) => trader.GetComponent<BuildingEntity>() is BuildingEntity building &&
            building.health >= 200f;

        private static int UpdateStock(TraderScript trader, TraderStockState state, bool force)
        {
            int added = 0;
            int depth = WorldGeneration.world ? WorldGeneration.world.biomeDepth : 0;
            foreach (var (id, listing) in GetListings(trader, state, depth))
            {
                if (!TryItem(id, out var item) || !CanTrade(item)) continue;
                bool first = !state.Offers.TryGetValue(listing, out var offer);
                if (first) state.Offers.Add(listing, offer = new StockOffer());
                offer.Live.RemoveWhere(entry => !trader.items.Contains(entry));
                int missing = listing.Count - offer.Live.Count;
                if (missing <= 0) { offer.RefillAt = 0f; continue; }
                if (!force && !first)
                {
                    if (listing.Seconds <= 0f) continue;
                    if (offer.RefillAt == 0f) offer.RefillAt = Time.time + listing.Seconds;
                    if (Time.time < offer.RefillAt) continue;
                }
                int count = Math.Min(missing, byte.MaxValue - trader.items.Count);
                if (count <= 0) continue;
                int value = listing.BaseValue ?? Mathf.Clamp(item.DefaultValue(), 0, ushort.MaxValue);
                int insert = trader.items.FindLastIndex(entry => entry != null && (int)entry.preference <= (int)listing.Preference) + 1;
                for (int i = 0; i < count; i++)
                {
                    var row = new TraderItem { id = id, value = value, preference = listing.Preference };
                    trader.items.Insert(insert + i, row);
                    offer.Live.Add(row);
                }
                added += count;
                offer.RefillAt = 0f;
            }
            return added;
        }

        private static IEnumerable<(string Id, TraderListing Listing)> GetListings(TraderScript trader, TraderStockState state, int depth)
        {
            foreach (var rule in Rules.Values.ToArray())
            {
                if (!rule.MatchesLayer(depth)) continue;
                foreach (var listing in rule.Stock)
                    if (listing.Characters.Length == 0 || Array.IndexOf(listing.Characters, trader.character) >= 0)
                        yield return (rule.ItemId, listing);
            }
            foreach (var pool in Pools.Values)
            {
                if (!pool.Matches(trader, depth)) continue;
                if (!state.Choices.TryGetValue(pool, out var selected)) state.Choices.Add(pool, selected = pool.Choose());
                foreach (var listing in selected) yield return listing;
            }
        }

        private static void RefreshTrader(TraderScript trader)
        {
            if (TogetherTraderStock.Publish(trader)) return;
            var camera = PlayerCamera.main;
            if (camera && camera.currentTrader == trader && camera.tradeMenu.activeSelf)
            {
                camera.RefreshTraderInventories();
                camera.UpdateTradeTexts();
            }
        }

        internal static void Tick(WorldGeneration world)
        {
            if (world != WorldGeneration.world) return;
            if (TogetherSession.IsRemoteClient)
            {
                _replicaWorld = world;
                return;
            }
            // The connection role clears before the replicated Unity scene finishes unloading.
            if (!Authority) return;
            _replicaWorld = null;
            if (!world.worldExists || world.generatingWorld)
            {
                _scatteredWorld = null;
                return;
            }
            if (Rules.Count == 0 && Pools.Count == 0) return;
            if (_scatteredWorld != world || _scatteredDepth != world.biomeDepth)
            {
                _scatteredWorld = world;
                _scatteredDepth = world.biomeDepth;
                Scatter(world);
            }
            if (!_hasStock || Time.time < _nextTick) return;
            _nextTick = Time.time + .25f;
            foreach (var trader in Traders.Keys.ToArray())
            {
                if (!trader || trader.items == null) { Traders.Remove(trader); continue; }
                if (!CanStock(trader)) continue;
                if (!ReferenceEquals(Traders[trader].Inventory, trader.items)) StartStock(trader);
                if (UpdateStock(trader, Traders[trader], force: false) > 0) RefreshTrader(trader);
            }
        }

        private static void Scatter(WorldGeneration world)
        {
            if (world.biomeOverride != WorldGeneration.OverrideSceneType.None) return;
            int size = WorldGeneration.CHUNKSIZE;
            int budget = 4096;
            var occupied = new HashSet<Vector2Int>();
            foreach (var rule in Rules.Values.ToArray())
            {
                if (rule.Density <= 0f || !rule.MatchesLayer(world.biomeDepth) || !TryItem(rule.ItemId, out _)) continue;
                int seed = world.biomeDepth;
                foreach (char c in rule.Id) seed = unchecked(seed * 31 + c);
                var random = new System.Random(seed);
                for (int x = 0; x < world.chunkWidth && budget > 0; x++)
                for (int y = 0; y < world.chunkHeight && budget > 0; y++)
                {
                    int count = (int)rule.Density;
                    if (random.NextDouble() < rule.Density - count) count++;
                    int minX = Math.Max(2, x * size), maxX = Math.Min((x + 1) * size, (int)world.width - 2);
                    int minY = Math.Max(3, y * size), maxY = Math.Min((y + 1) * size, (int)world.height - 2);
                    if (minX >= maxX || minY >= maxY) continue;
                    for (int i = 0; i < count && budget > 0; i++)
                    {
                        if (!FindGround(world, random, occupied, minX, maxX, minY, maxY, out var cell)) continue;
                        var go = Utils.Create(rule.ItemId, world.BlockToWorldPos(cell), 0f);
                        if (!go || !go.TryGetComponent<Item>(out var item)) continue;
                        occupied.Add(cell);
                        item.SetCondition(Mathf.Lerp(rule.MinCondition, rule.MaxCondition, (float)random.NextDouble()));
                        budget--;
                    }
                }
            }
        }

        private static bool FindGround(WorldGeneration world, System.Random random, HashSet<Vector2Int> occupied,
            int minX, int maxX, int minY, int maxY, out Vector2Int cell)
        {
            for (int attempt = 0; attempt < 24; attempt++)
            {
                int x = random.Next(minX, maxX);
                int top = random.Next(minY, maxY);
                for (int y = top; y >= Math.Max(minY, top - 16); y--)
                {
                    cell = new Vector2Int(x, y);
                    if (world.GetBlock(cell) == 0 && world.GetBlock(cell + Vector2Int.up) == 0 &&
                        TileRuntime.IsSolid(world.GetBlock(cell + Vector2Int.down)) &&
                        !WorldLiquids.TryGetAt(cell, out _) && !(FluidManager.main && FluidManager.main.GetLiquid(x, y) > 0) &&
                        !occupied.Contains(cell)) return true;
                }
            }
            cell = default;
            return false;
        }

        private sealed class TraderStockState
        {
            internal readonly List<TraderItem> Inventory;
            internal readonly Dictionary<TraderListing, StockOffer> Offers = new Dictionary<TraderListing, StockOffer>();
            internal readonly Dictionary<TraderStockPool, (string, TraderListing)[]> Choices =
                new Dictionary<TraderStockPool, (string, TraderListing)[]>();
            internal TraderStockState(List<TraderItem> inventory) => Inventory = inventory;
        }

        private sealed class StockOffer
        {
            internal readonly HashSet<TraderItem> Live = new HashSet<TraderItem>();
            internal float RefillAt;
        }
    }
}
