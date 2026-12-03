using System;
using System.Collections.Generic;
using System.Linq;
using ScavLib.content;

namespace ScavLib.item
{
    /// <summary>Chooses weighted offers for each trader when its native inventory is generated.</summary>
    public sealed class TraderStockPoolBuilder
    {
        private readonly string _id, _owner;
        private readonly int _choices;
        private readonly List<(string Id, float Weight, TraderListing Listing)> _entries =
            new List<(string, float, TraderListing)>();
        private int[] _layers = Array.Empty<int>(), _characters = Array.Empty<int>();

        private TraderStockPoolBuilder(string id, string owner, int choices)
        {
            _id = id;
            _owner = owner;
            _choices = choices;
        }

        public static TraderStockPoolBuilder Create(string id, string owner, int choices = 1) =>
            new TraderStockPoolBuilder(id, owner, choices);

        public TraderStockPoolBuilder OnLayers(params int[] layers) { _layers = layers?.ToArray() ?? Array.Empty<int>(); return this; }
        public TraderStockPoolBuilder ForCharacters(params int[] characters) { _characters = characters?.ToArray() ?? Array.Empty<int>(); return this; }

        /// <summary>Adds one weighted choice. A selected offer retains its quantity and restock rules.</summary>
        public TraderStockPoolBuilder Add(string itemId, int weight = 1, int count = 1, int? baseValue = null,
            float restockSeconds = 0f, TraderScript.TraderItemPreference preference = TraderScript.TraderItemPreference.Indifferent) =>
            Add(itemId, (float)weight, count, baseValue, restockSeconds, preference);

        /// <summary>Adds a choice whose fractional ticket count is rolled once per generated stock list.</summary>
        public TraderStockPoolBuilder Add(string itemId, float weight, int count = 1, int? baseValue = null,
            float restockSeconds = 0f, TraderScript.TraderItemPreference preference = TraderScript.TraderItemPreference.Indifferent)
        {
            _entries.Add((itemId, weight, new TraderListing(count, baseValue, restockSeconds, preference, Array.Empty<int>())));
            return this;
        }

        public ContentRegistrationResult Register()
        {
            ContentReloadTransaction.RequirePublication();
            HotReload.RequireMainThread();
            string owner = ContentRegistrationResult.ResolveOwner(_owner);
            ContentRegistrationResult Fail(string field, string problem) =>
                ContentRegistrationResult.Failed("trader-stock-pool", _id, owner, problem, field, "InvalidTraderStockPool");

            if (!world.TileRuntime.ValidKey(_id) || !world.TileRuntime.ValidKey(owner)) return Fail("id", "Use a Mod GUID and ASCII pool ID.");
            if (!patches.ItemEconomyPatches.Available) return Fail("runtime", "The trader stock integration is unavailable.");
            if (_choices < 1 || _choices > Math.Min(32, _entries.Count)) return Fail("choices", "Choose 1 to 32 distinct offers from the pool.");
            if (_layers.Any(layer => layer < 0)) return Fail("layers", "Use zero-based layer depths.");
            if (_characters.Any(character => character < 0 || character > 255)) return Fail("characters", "Provide valid trader character IDs.");
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _entries.Count; i++)
            {
                var (id, weight, listing) = _entries[i];
                string field = $"entries[{i}]";
                if (!ContentRegistrationResult.IsValidId(id) || !ids.Add(id)) return Fail(field + ".itemId", "Provide a unique item ID.");
                if (CustomItemRegistry.ItemsInitialized && (!ItemEconomy.TryItem(id, out var item) || !ItemEconomy.CanTrade(item)))
                    return Fail(field + ".itemId", $"'{id}' is missing or untradeable.");
                if (!(weight > 0f && weight <= 1000f)) return Fail(field + ".weight", "Use a weight above 0 and at most 1000.");
                if (listing.Count < 1 || listing.Count > 32) return Fail(field + ".count", "Use 1 to 32 units.");
                if (listing.BaseValue < 0 || listing.BaseValue > ushort.MaxValue) return Fail(field + ".baseValue", "Use a base value from 0 to 65535.");
                if (!(listing.Seconds >= 0f && listing.Seconds <= 86400f)) return Fail(field + ".restockSeconds", "Use 0 to 86400 gameplay seconds.");
                if (!Enum.IsDefined(typeof(TraderScript.TraderItemPreference), listing.Preference))
                    return Fail(field + ".preference", "Provide a native trade preference.");
            }

            var pool = new TraderStockPool(_choices, _layers, _characters, _entries.ToArray());
            return ItemEconomy.RegisterPool(owner + ":" + _id, pool) ?
                ContentRegistrationResult.Registered.ForContent("trader-stock-pool", _id, owner) : Fail("id", "This pool has already been registered.");
        }
    }

    internal sealed class TraderStockPool
    {
        private readonly int _choices;
        private readonly int[] _layers, _characters;
        private readonly (string Id, float Weight, TraderListing Listing)[] _entries;

        internal TraderStockPool(int choices, int[] layers, int[] characters, (string, float, TraderListing)[] entries)
        {
            _choices = choices;
            _layers = layers;
            _characters = characters;
            _entries = entries;
        }

        internal bool Matches(TraderScript trader, int depth) => (_layers.Length == 0 || Array.IndexOf(_layers, depth) >= 0) &&
            (_characters.Length == 0 || Array.IndexOf(_characters, trader.character) >= 0);

        internal (string Id, TraderListing Listing)[] Choose()
        {
            var remaining = _entries.Where(entry => ItemEconomy.TryItem(entry.Id, out var item) && ItemEconomy.CanTrade(item))
                .Select(entry => (entry.Id, Weight: ItemEconomy.RollTickets(entry.Weight), entry.Listing))
                .Where(entry => entry.Weight > 0).ToList();
            var selected = new List<(string, TraderListing)>();
            while (remaining.Count > 0 && selected.Count < _choices)
            {
                int roll = UnityEngine.Random.Range(0, remaining.Sum(entry => entry.Weight));
                int index = 0;
                while (roll >= remaining[index].Weight) roll -= remaining[index++].Weight;
                var choice = remaining[index];
                selected.Add((choice.Id, choice.Listing));
                remaining.RemoveAt(index);
            }
            return selected.ToArray();
        }
    }
}
