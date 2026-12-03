using System;
using System.Collections.Generic;
using System.Linq;
using ScavLib.content;
using ScavLib.item.patches;
using ScavLib.world;

namespace ScavLib.item
{
    /// <summary>Declares where an existing item can be found and which traders carry it.</summary>
    public sealed class ItemDistributionBuilder
    {
        private readonly string _id, _owner, _itemId;
        private readonly List<LootPlacement> _loot = new List<LootPlacement>();
        private readonly List<TraderListing> _stock = new List<TraderListing>();
        private int[] _layers = Array.Empty<int>();
        private float _perChunk, _minCondition = 1f, _maxCondition = 1f;
        private bool _scatter, _accepted;

        private ItemDistributionBuilder(string id, string owner, string itemId)
        { _id = id; _owner = owner; _itemId = itemId; }

        public static ItemDistributionBuilder Create(string id, string owner, string itemId) =>
            new ItemDistributionBuilder(id, owner, itemId);

        /// <summary>Limits all entries in this declaration to the selected zero-based depths.</summary>
        public ItemDistributionBuilder OnLayers(params int[] layers)
        {
            _layers = (layers ?? Array.Empty<int>()).Distinct().ToArray();
            return this;
        }

        /// <summary>Adds whole tickets to a native loot category.</summary>
        public ItemDistributionBuilder InLootPool(string category, int weight = 1, params string[] sources) =>
            InLootPool(category, (float)weight, sources);

        /// <summary>Adds loot tickets. The fractional part has one outcome per run, layer and pool contribution.</summary>
        /// <remarks>Sources are building IDs, "corpse", or the explicit "trader" source for native trader inventory.</remarks>
        public ItemDistributionBuilder InLootPool(string category, float weight, params string[] sources)
        {
            _loot.Add(new LootPlacement(category, weight, (sources ?? Array.Empty<string>()).ToArray()));
            return this;
        }

        /// <summary>Spawns loose items on open ground during layer generation, using fractional chances per chunk.</summary>
        public ItemDistributionBuilder Scatter(float perChunk, float minCondition = 1f, float maxCondition = 1f)
        {
            _scatter = true;
            _perChunk = perChunk;
            _minCondition = minCondition;
            _maxCondition = maxCondition;
            return this;
        }

        /// <summary>Stocks selected trader characters. Omit characters for all and use zero seconds to disable automatic restock.</summary>
        public ItemDistributionBuilder Stock(int count = 1, int? baseValue = null, float restockSeconds = 0f,
            TraderScript.TraderItemPreference preference = TraderScript.TraderItemPreference.Indifferent, params int[] characters)
        {
            _stock.Add(new TraderListing(count, baseValue, restockSeconds, preference,
                (characters ?? Array.Empty<int>()).Distinct().ToArray()));
            return this;
        }

        public ContentRegistrationResult RegistrationResult { get; private set; }

        public bool Register()
        {
            if (_accepted) return true;
            string owner = ContentRegistrationResult.ResolveOwner(_owner);
            var issue = Validate(owner).FirstOrDefault();
            string error = issue.Message == null ? null : $"{issue.Path}: {issue.Message}";
            if (error == null && CustomItemRegistry.ItemsInitialized && !ItemEconomy.TryItem(_itemId, out _))
                error = $"itemId: Unknown item '{_itemId}'.";
            if (error == null)
                error = ItemEconomy.Register(new ItemDistribution(owner + ":" + _id, _itemId, _layers,
                    _loot.ToArray(), _stock.ToArray(), _scatter ? _perChunk : 0f, _minCondition, _maxCondition));
            _accepted = error == null;
            RegistrationResult = _accepted ? ContentRegistrationResult.Registered :
                ContentRegistrationResult.Failed("itemDistribution", _id, owner, error);
            return _accepted;
        }

        internal ContentPreflightDefinition SnapshotForPreflight()
        {
            var snapshot = new ContentPreflightDefinition("itemDistribution", _id, _owner) { AlreadyAccepted = _accepted };
            snapshot.WorldIssues = Validate(snapshot.Owner).ToArray();
            if (ContentRegistrationResult.IsValidId(_itemId))
                snapshot.WorldReferences = new[] { ("item", _itemId, "itemId") };
            return snapshot;
        }

        private IEnumerable<(string Code, string Path, string Message)> Validate(string owner)
        {
            if (!TileRuntime.ValidKey(_id)) yield return ("InvalidId", "id", "Provide an ASCII rule ID.");
            if (!TileRuntime.ValidKey(owner)) yield return ("InvalidOwner", "owner", "Provide the registering mod's ASCII GUID.");
            if (!ContentRegistrationResult.IsValidId(_itemId)) yield return ("InvalidReference", "itemId", "Provide an item ID.");
            if (!ItemEconomyPatches.Available) yield return ("Unavailable", "runtime", "The item distribution integration is unavailable.");
            if (_accepted) yield break;
            if (_layers.Any(layer => layer < 0)) yield return ("InvalidLayer", "layers", "Use zero-based depths.");
            if (_loot.Count == 0 && _stock.Count == 0 && !_scatter)
                yield return ("MissingDistribution", "distribution", "Add loot, loose spawns or trader stock.");
            for (int i = 0; i < _loot.Count; i++)
            {
                var loot = _loot[i];
                if (!TileRuntime.ValidKey(loot.Category) || loot.Sources.Any(source => !TileRuntime.ValidKey(source)))
                    yield return ("InvalidPool", $"loot[{i}].pool", "Provide a category and valid source IDs.");
                if (!(loot.Weight > 0f && loot.Weight <= 128f))
                    yield return ("InvalidWeight", $"loot[{i}].weight", "Use a ticket weight above 0 and at most 128.");
            }
            if (_scatter)
            {
                if (!(_perChunk > 0f && _perChunk <= 8f))
                    yield return ("InvalidDensity", "scatter.perChunk", "Use a density above 0 and at most 8.");
                if (!(_minCondition >= 0f && _minCondition <= _maxCondition && _maxCondition <= 1f))
                    yield return ("InvalidCondition", "scatter.condition", "Use an ordered range from 0 to 1.");
            }
            for (int i = 0; i < _stock.Count; i++)
            {
                var listing = _stock[i];
                if (listing.Count < 1 || listing.Count > 32)
                    yield return ("InvalidStock", $"stock[{i}].count", "Use 1 to 32 units.");
                if (listing.BaseValue < 0 || listing.BaseValue > ushort.MaxValue)
                    yield return ("InvalidPrice", $"stock[{i}].baseValue", "Use a base value from 0 to 65535.");
                if (!(listing.Seconds >= 0f && listing.Seconds <= 86400f))
                    yield return ("InvalidRestock", $"stock[{i}].restockSeconds", "Use 0 to 86400 gameplay seconds.");
                if (listing.Characters.Any(character => character < 0 || character > 255) ||
                    !Enum.IsDefined(typeof(TraderScript.TraderItemPreference), listing.Preference))
                    yield return ("InvalidTrader", $"stock[{i}].trader", "Provide trader characters and a valid preference.");
            }
            if (_stock.Count > 0 && ItemEconomy.TryItem(_itemId, out var item) && !ItemEconomy.CanTrade(item))
                yield return ("UntradeableItem", "stock", $"'{_itemId}' is untradeable.");
        }
    }

    public static class WorldLoot
    {
        /// <summary>Previews the native and SLA tickets used by the selected source in the current run.</summary>
        /// <remarks>Without an active run or before receiving its seed from the host, only whole tickets are available.</remarks>
        public static IReadOnlyList<string> GetPoolEntries(string category, int depth, string source = null) =>
            ItemEconomy.GetPoolEntries(category, depth, source);
    }

    public static class TraderStock
    {
        /// <summary>Refills registered offers at this trader on the host or in single player.</summary>
        public static int Refill(TraderScript trader) => ItemEconomy.Refill(trader);
    }

    internal sealed class ItemDistribution
    {
        internal readonly string Id, ItemId;
        internal readonly int[] Layers;
        internal readonly LootPlacement[] Loot;
        internal readonly TraderListing[] Stock;
        internal readonly float Density, MinCondition, MaxCondition;

        internal ItemDistribution(string id, string itemId, int[] layers, LootPlacement[] loot, TraderListing[] stock,
            float density, float minCondition, float maxCondition)
        {
            Id = id; ItemId = itemId; Layers = layers; Loot = loot; Stock = stock;
            Density = density; MinCondition = minCondition; MaxCondition = maxCondition;
        }

        internal bool MatchesLayer(int depth) => Layers.Length == 0 || Array.IndexOf(Layers, depth) >= 0;
    }

    internal readonly struct LootPlacement
    {
        internal readonly string Category;
        internal readonly float Weight;
        internal readonly string[] Sources;
        internal LootPlacement(string category, float weight, string[] sources)
        { Category = category; Weight = weight; Sources = sources; }
        internal bool MatchesSource(string source) => Sources.Length == 0 ||
            Sources.Any(candidate => string.Equals(candidate, source, StringComparison.OrdinalIgnoreCase));
    }

    internal sealed class TraderListing
    {
        internal readonly int Count;
        internal readonly int? BaseValue;
        internal readonly float Seconds;
        internal readonly TraderScript.TraderItemPreference Preference;
        internal readonly int[] Characters;
        internal TraderListing(int count, int? baseValue, float seconds, TraderScript.TraderItemPreference preference, int[] characters)
        { Count = count; BaseValue = baseValue; Seconds = seconds; Preference = preference; Characters = characters; }
    }
}
