using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using ScavLib.assets;
using ScavLib.content;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace ScavLib.world
{
    public enum WorldTilePattern { Scatter, Vein, DenseVein, Stripe }
    public enum WorldTileRegion { Anywhere, Interior, Outskirts }

    /// <summary>Registers a terrain tile addressed by its owner and ID.</summary>
    public sealed class WorldTileBuilder
    {
        private readonly string _id;
        private readonly string _owner;
        private string _name;
        private Sprite _sprite;
        private Color _color = Color.white;
        private Tile.ColliderType _collision = Tile.ColliderType.Grid;
        private int _fallback = 1;
        private float _health = 100f;
        private bool _metallic;
        private bool _slippery;
        private float _toxicity;
        private Body.SleepQuality _sleep = Body.SleepQuality.Okay;
        private bool _noVariation;
        private string _hitSound = "rock";
        private string _stepSound = "Rock";
        private ModAsset<AudioClip> _hitSoundAsset;
        private ModAsset<AudioClip> _stepSoundAsset;
        private readonly List<TileGeneration> _generation = new List<TileGeneration>();
        private ushort? _blockIndex;
        private Action<WorldTileState> _onBreak;
        private readonly List<PlaceableDrop> _drops = new List<PlaceableDrop>();
        private readonly JObject _data = new JObject();
        private readonly HashSet<string> _invalidData = new HashSet<string>(StringComparer.Ordinal);
        private WorldTileDefinition _registered;

        private WorldTileBuilder(string id, string owner)
        {
            _id = id;
            _owner = owner;
        }

        public static WorldTileBuilder Create(string id, string owner) => new WorldTileBuilder(id, owner);

        /// <summary>Reserves an optional process-local block index. Saves and peers identify the tile by its stable ID.</summary>
        public WorldTileBuilder WithBlockIndex(ushort index)
        {
            _blockIndex = index;
            return this;
        }

        public WorldTileBuilder Display(string name, Sprite sprite, Color? tint = null, bool noVariation = false)
        {
            _name = name;
            _sprite = sprite;
            _color = tint ?? Color.white;
            _noVariation = noVariation;
            return this;
        }

        /// <summary>Sets collision and the vanilla block visible before SLA sync or to a peer without SLA.</summary>
        public WorldTileBuilder Collision(Tile.ColliderType collider, int? vanillaFallback = null)
        {
            _collision = collider;
            _fallback = vanillaFallback ?? (collider == Tile.ColliderType.None ? 0 : 1);
            return this;
        }

        public WorldTileBuilder Durability(float health, bool metallic = false)
        {
            _health = health;
            _metallic = metallic;
            return this;
        }

        public WorldTileBuilder Surface(bool slippery = false, float toxicity = 0f, Body.SleepQuality sleep = Body.SleepQuality.Okay)
        {
            _slippery = slippery;
            _toxicity = toxicity;
            _sleep = sleep;
            return this;
        }

        /// <summary>Sets a native hit sound key and native footstep group.</summary>
        public WorldTileBuilder Sounds(string hit, string footsteps)
        {
            _hitSound = hit;
            _stepSound = footsteps;
            _hitSoundAsset = _stepSoundAsset = null;
            return this;
        }

        /// <summary>Uses registered positional audio for tile damage and, optionally, native footsteps.</summary>
        public WorldTileBuilder WithSoundAssets(ModAsset<AudioClip> hit, ModAsset<AudioClip> footsteps = null)
        {
            _hitSoundAsset = hit ?? throw new ArgumentNullException(nameof(hit));
            _stepSoundAsset = footsteps;
            return this;
        }

        /// <summary>Sets the chance of dropping a group of items when damage breaks the tile.</summary>
        public WorldTileBuilder DropsItem(string itemId, int count = 1, float condition = 1f, float chance = 1f)
        {
            _drops.Add(new PlaceableDrop(itemId, count, condition, chance));
            return this;
        }

        /// <summary>Generates groups in native terrain on new layers. Use one cell per group for scattered tiles.</summary>
        /// <param name="groups">Maximum number of groups per eligible layer.</param>
        /// <param name="cellsPerGroup">Maximum length of a random walk from each group origin.</param>
        /// <param name="replace">Native block ID to replace.</param>
        /// <param name="layers">Zero-based layer depths. Omit to generate on every layer.</param>
        public WorldTileBuilder Generate(int groups, int cellsPerGroup = 1, int replace = 1, params int[] layers) =>
            Generate(cellsPerGroup == 1 ? WorldTilePattern.Scatter : WorldTilePattern.Vein,
                groups, cellsPerGroup, replace, WorldTileRegion.Anywhere, layers);

        /// <summary>Generates a shape in the selected region of eligible new layers.</summary>
        public WorldTileBuilder Generate(WorldTilePattern pattern, int groups, int cellsPerGroup = 1, int replace = 1,
            WorldTileRegion region = WorldTileRegion.Anywhere, params int[] layers)
        {
            _generation.Clear();
            return AlsoGenerate(pattern, groups, cellsPerGroup, replace, region, layers);
        }

        /// <summary>Adds a generation rule so one tile can use separate interior and outskirts distributions.</summary>
        public WorldTileBuilder AlsoGenerate(WorldTilePattern pattern, int groups, int cellsPerGroup = 1, int replace = 1,
            WorldTileRegion region = WorldTileRegion.Anywhere, params int[] layers)
        {
            _generation.Add(new TileGeneration(pattern, region, groups, cellsPerGroup, replace, layers?.ToArray() ?? Array.Empty<int>()));
            return this;
        }

        /// <summary>Sets a generation rule with a possibly fractional number of groups per native map chunk.</summary>
        public WorldTileBuilder GenerateByDensity(WorldTilePattern pattern, float groupsPerChunk, int cellsPerGroup = 1,
            int replace = 1, WorldTileRegion region = WorldTileRegion.Anywhere, params int[] layers)
        {
            _generation.Clear();
            return AlsoGenerateByDensity(pattern, groupsPerChunk, cellsPerGroup, replace, region, layers);
        }

        /// <summary>Adds a density rule alongside any existing generation rules.</summary>
        public WorldTileBuilder AlsoGenerateByDensity(WorldTilePattern pattern, float groupsPerChunk, int cellsPerGroup = 1,
            int replace = 1, WorldTileRegion region = WorldTileRegion.Anywhere, params int[] layers)
        {
            _generation.Add(new TileGeneration(pattern, region, 0, cellsPerGroup, replace,
                layers?.ToArray() ?? Array.Empty<int>(), groupsPerChunk));
            return this;
        }

        /// <summary>Runs only on the authority, after damage removes a tile.</summary>
        public WorldTileBuilder OnBroken(Action<WorldTileState> effect)
        {
            _onBreak = effect ?? throw new ArgumentNullException(nameof(effect));
            return this;
        }

        /// <summary>Adds read-only metadata for other parts of the registering mod.</summary>
        public WorldTileBuilder WithData(string key, string value) =>
            WithTypedData(key, new JValue(value ?? throw new ArgumentNullException(nameof(value))));

        /// <summary>Adds a detached JSON value, including numbers, booleans, arrays and objects.</summary>
        public WorldTileBuilder WithTypedData(string key, JToken value)
        {
            if (!ContentRegistrationResult.IsValidId(key)) throw new ArgumentException("Provide a metadata key.", nameof(key));
            if (value == null) throw new ArgumentNullException(nameof(value));
            if (ValidMetadata(value, 0))
            {
                _invalidData.Remove(key);
                _data[key] = value.DeepClone();
            }
            else _invalidData.Add(key);
            return this;
        }

        private static bool ValidMetadata(JToken value, int depth)
        {
            if (depth > 16) return false;
            switch (value.Type)
            {
                case JTokenType.Object: return ((JObject)value).Properties().All(property => ValidMetadata(property.Value, depth + 1));
                case JTokenType.Array: return value.All(entry => ValidMetadata(entry, depth + 1));
                case JTokenType.Float:
                    double number = (double)value;
                    return !double.IsNaN(number) && !double.IsInfinity(number);
                case JTokenType.Integer:
                case JTokenType.Boolean:
                case JTokenType.String:
                case JTokenType.Null: return true;
                default: return false;
            }
        }

        public ContentRegistrationResult RegistrationResult { get; private set; }

        public bool Register(out WorldTileDefinition definition)
        {
            if (_registered != null) { definition = _registered; return true; }
            string owner = ContentRegistrationResult.ResolveOwner(_owner);
            var issue = Validate(owner).FirstOrDefault();
            if (issue.Message == null)
                issue = TileRuntime.Register(Build(owner), _blockIndex, out _registered);
            if (_registered != null)
            {
                _hitSoundAsset?.PublishLoaded();
                _stepSoundAsset?.PublishLoaded();
            }
            definition = _registered;
            RegistrationResult = issue.Message == null ? ContentRegistrationResult.Registered.ForContent("tile", _id, owner) :
                ContentRegistrationResult.Failed("tile", _id, owner, $"{issue.Path}: {issue.Message}", issue.Path, issue.Code);
            return issue.Message == null;
        }

        internal ContentPreflightDefinition SnapshotForPreflight()
        {
            var snapshot = new ContentPreflightDefinition("tile", _id, _owner)
            {
                AlreadyAccepted = _registered != null,
                WorldTileIndex = _registered?.BlockIndex ?? _blockIndex
            };
            snapshot.WorldIssues = Validate(snapshot.Owner).ToArray();
            snapshot.WorldDropIds = (_registered?.Drops ?? _drops.ToArray()).Select(drop => drop.Id).ToArray();
            if (_registered == null)
                snapshot.AssetReferences = new[] { (Path: "sounds.hit.id", Sound: _hitSoundAsset),
                    (Path: "sounds.footsteps.id", Sound: _stepSoundAsset) }
                    .Where(entry => entry.Sound != null)
                    .Select(entry => (entry.Sound.Owner, entry.Sound.Id, entry.Path, (object)entry.Sound)).ToArray();
            return snapshot;
        }

        private WorldTileDefinition Build(string owner) => new WorldTileDefinition(owner + ":" + _id, _sprite, _color,
            _collision, (ushort)_fallback, new BlockInfo
            {
                health = _health, name = _name ?? _id, noVariation = _noVariation, metallic = _metallic,
                slippery = _slippery, toxicity = _toxicity, sleep = _sleep, hitsound = _hitSound,
                stepsound = _stepSoundAsset == null ? _stepSound :
                    TileWorldPatch.AssetStepPrefix + _stepSoundAsset.Owner + ":" + _stepSoundAsset.Id
            }, _drops.ToArray(), _generation.ToArray(), _onBreak, (JObject)_data.DeepClone(), _hitSoundAsset);

        private IEnumerable<(string Code, string Path, string Message)> Validate(string owner)
        {
            if (!TileRuntime.ValidKey(_id)) yield return ("InvalidId", "id", "Use an ASCII ID with letters, digits, dots, underscores, or hyphens.");
            if (!TileRuntime.ValidKey(owner)) yield return ("InvalidOwner", "owner", "Provide the registering mod's ASCII GUID.");
            if (!TileRuntime.Available) yield return ("Unavailable", "runtime", "The terrain integration is unavailable.");
            if (_registered != null) yield break;
            foreach (string key in _invalidData.OrderBy(value => value, StringComparer.Ordinal))
                yield return ("InvalidMetadata", $"metadata[{key}]", "Use finite JSON values nested no more than 16 levels.");
            if (_blockIndex is ushort index && !TileRuntime.ValidLocalIndex(index))
                yield return ("InvalidBlockIndex", "blockIndex", "Choose an SLA local index between 256 and 4095.");
            if (_sprite == null) yield return ("MissingSprite", "sprite", "Provide an available tile sprite.");
            if (_name != null && string.IsNullOrWhiteSpace(_name)) yield return ("InvalidName", "name", "Provide a display name or omit it.");
            if (!Fraction(_color.r) || !Fraction(_color.g) || !Fraction(_color.b) || !Fraction(_color.a))
                yield return ("InvalidTint", "tint", "Every tint channel must be between 0 and 1.");
            if (!Enum.IsDefined(typeof(Tile.ColliderType), _collision))
                yield return ("InvalidCollider", "collision", "Choose a Unity tile collider type.");
            if (_fallback < 0 || _fallback >= TileRuntime.NativeTileCount)
                yield return ("InvalidFallback", "fallback", "Choose a vanilla block ID available in this game build.");
            else if ((_collision == Tile.ColliderType.None) != (_fallback == 0))
                yield return ("InvalidFallback", "fallback", "Use air for a passable tile and a solid fallback for a collidable tile.");
            if (_health <= 0f || !PlaceableRuntime.IsFinite(_health))
                yield return ("InvalidDurability", "durability", "Health must be finite and positive.");
            if (_toxicity < 0f || !PlaceableRuntime.IsFinite(_toxicity))
                yield return ("InvalidToxicity", "surface.toxicity", "Toxicity must be finite and nonnegative.");
            if (!Enum.IsDefined(typeof(Body.SleepQuality), _sleep))
                yield return ("InvalidSleepQuality", "surface.sleep", "Choose a native sleep quality.");
            if (_hitSoundAsset == null && !ContentRegistrationResult.IsValidId(_hitSound))
                yield return ("InvalidSound", "sounds.hit", "Provide a hit sound key.");
            if (_stepSoundAsset == null && !TileRuntime.HasFootsteps(_stepSound))
                yield return ("UnknownFootsteps", "sounds.footsteps", "Choose a native footstep group.");
            var hitIssue = _hitSoundAsset?.Check();
            if (hitIssue != null) yield return (hitIssue.Code, "sounds.hit." + hitIssue.Path, hitIssue.Message);
            var stepIssue = _stepSoundAsset?.Check();
            if (stepIssue != null) yield return (stepIssue.Code, "sounds.footsteps." + stepIssue.Path, stepIssue.Message);
            if (_hitSoundAsset != null && _stepSoundAsset != null && _hitSoundAsset.Id == _stepSoundAsset.Id &&
                _hitSoundAsset.Owner == _stepSoundAsset.Owner && !ReferenceEquals(_hitSoundAsset, _stepSoundAsset))
                yield return ("IdConflict", "sounds.footsteps.id", "Use the same sound declaration or a different asset ID.");
            for (int ruleIndex = 0; ruleIndex < _generation.Count; ruleIndex++)
            {
                var rule = _generation[ruleIndex];
                string path = ruleIndex == 0 ? "generation" : $"generation[{ruleIndex}]";
                if (!Enum.IsDefined(typeof(WorldTilePattern), rule.Pattern))
                    yield return ("InvalidGeneration", path + ".pattern", "Choose a supported terrain pattern.");
                if (!Enum.IsDefined(typeof(WorldTileRegion), rule.Region))
                    yield return ("InvalidGeneration", path + ".region", "Choose a supported terrain region.");
                if (rule.GroupsPerChunk is float density && !(density >= 0f && density <= 1024f))
                    yield return ("InvalidGeneration", path + ".groupsPerChunk", "Choose a finite density from 0 to 1024 groups per chunk.");
                if (!rule.GroupsPerChunk.HasValue && (rule.Groups < 1 || rule.Groups > 1024))
                    yield return ("InvalidGeneration", path + ".groups", "Choose between 1 and 1024 groups per layer.");
                if (rule.Cells < 1 || rule.Cells > 64)
                    yield return ("InvalidGeneration", path + ".cellsPerGroup", "Choose between 1 and 64 cells per group.");
                else if (rule.Pattern == WorldTilePattern.Scatter && rule.Cells != 1)
                    yield return ("InvalidGeneration", path + ".cellsPerGroup", "Scatter places one cell per group.");
                if (rule.Replace <= 0 || rule.Replace >= TileRuntime.NativeTileCount)
                    yield return ("InvalidGeneration", path + ".replace", "Choose a solid vanilla block ID.");
                if (rule.Layers.Any(layer => layer < 0))
                    yield return ("InvalidGeneration", path + ".layers", "Use zero-based layer depths.");
            }
            for (int i = 0; i < _drops.Count; i++)
            {
                var drop = _drops[i];
                if (!ContentRegistrationResult.IsValidId(drop.Id))
                    yield return ("InvalidReference", $"drops[{i}].id", "Provide a valid item ID.");
                if (drop.Count <= 0)
                    yield return ("InvalidDropCount", $"drops[{i}].count", "Drop count must be positive.");
                if (!Fraction(drop.Condition))
                    yield return ("InvalidDropCondition", $"drops[{i}].condition", "Condition must be between 0 and 1.");
                if (!Fraction(drop.Chance))
                    yield return ("InvalidDropChance", $"drops[{i}].chance", "Chance must be between 0 and 1.");
            }
        }

        private static bool Fraction(float value) => value >= 0f && value <= 1f;
    }

    /// <summary>A registered terrain type. Coordinates passed to this API are world grid cells.</summary>
    public sealed class WorldTileDefinition
    {
        private readonly JObject _metadata;

        internal WorldTileDefinition(string id, Sprite sprite, Color color, Tile.ColliderType collision,
            ushort fallback, BlockInfo info, PlaceableDrop[] drops, TileGeneration[] generation,
            Action<WorldTileState> onBreak, JObject metadata, ModAsset<AudioClip> hitSoundAsset)
        {
            Id = id;
            Owner = id.Substring(0, id.IndexOf(':'));
            Sprite = sprite;
            Tint = color;
            Collider = collision;
            Fallback = fallback;
            Info = info;
            Drops = drops;
            Generation = generation;
            OnBreak = onBreak;
            _metadata = metadata;
            Data = new ReadOnlyDictionary<string, string>(metadata.Properties().Where(property => property.Value.Type == JTokenType.String)
                .ToDictionary(property => property.Name, property => (string)property.Value, StringComparer.Ordinal));
            HitSoundAsset = hitSoundAsset;
        }

        public string Id { get; }
        public string Owner { get; }
        /// <summary>The active game's numeric handle. Store Id for saves, packets and cross-mod references.</summary>
        public ushort BlockIndex => Index;
        public string Name => Info.name;
        public float Health => Info.health;
        /// <summary>The legacy view of string metadata.</summary>
        public IReadOnlyDictionary<string, string> Data { get; }

        /// <summary>Reads matching JSON scalars or returns a detached JSON token. Missing or incompatible values return false.</summary>
        public bool TryGetData<T>(string key, out T value)
        {
            value = default;
            var token = key == null ? null : _metadata[key];
            if (token == null) return false;
            if (typeof(JToken).IsAssignableFrom(typeof(T)) && token is T)
            {
                value = (T)(object)token.DeepClone();
                return true;
            }
            if (!(token is JValue scalar)) return false;
            if (typeof(T) == typeof(string) && token.Type == JTokenType.String)
            { value = (T)(object)(string)token; return true; }
            if (typeof(T) == typeof(bool) && token.Type == JTokenType.Boolean)
            { value = (T)(object)(bool)token; return true; }
            if (!typeof(T).IsPrimitive && typeof(T) != typeof(decimal)) return false;
            var type = Type.GetTypeCode(typeof(T));
            bool integral = type >= TypeCode.SByte && type <= TypeCode.UInt64;
            bool fractional = type >= TypeCode.Single && type <= TypeCode.Decimal;
            if (!(integral && token.Type == JTokenType.Integer) &&
                !(fractional && (token.Type == JTokenType.Float || token.Type == JTokenType.Integer))) return false;
            try
            {
                var converted = Convert.ChangeType(token.Type == JTokenType.Integer && integral
                    ? scalar.ToString(CultureInfo.InvariantCulture) : scalar.Value, typeof(T), CultureInfo.InvariantCulture);
                if (converted is float number && float.IsInfinity(number)) return false;
                value = (T)converted;
                return true;
            }
            catch (Exception ex) when (ex is InvalidCastException || ex is OverflowException || ex is FormatException) { return false; }
        }

        internal JObject CopyTypedMetadata() => new JObject(_metadata.Properties()
            .Where(property => property.Value.Type != JTokenType.String).Select(property => property.DeepClone()));
        internal Sprite Sprite { get; }
        internal Color Tint { get; }
        internal Tile.ColliderType Collider { get; }
        internal ushort Fallback { get; }
        internal BlockInfo Info { get; }
        internal ModAsset<AudioClip> HitSoundAsset { get; }
        internal PlaceableDrop[] Drops { get; }
        internal TileGeneration[] Generation { get; }
        internal Action<WorldTileState> OnBreak { get; }
        internal ushort Index { get; set; }
        internal Tile Tile { get; set; }

        /// <summary>Places this definition on the authority. Only empty cells are accepted by default.</summary>
        public bool TryPlace(Vector2Int cell, out string error, bool replaceExisting = false) =>
            TileRuntime.TryPlace(this, cell, replaceExisting, out error);

        /// <summary>Damages a cell occupied by this definition and applies its break effect if health reaches zero.</summary>
        public bool TryDamage(Vector2Int cell, float damage) => TileRuntime.TryDamage(this, cell, damage);

        /// <summary>Removes this definition from the cell without a break effect or loot.</summary>
        public bool TryRemove(Vector2Int cell) => TileRuntime.TryRemove(this, cell);
    }

    /// <summary>The current state of a registered tile in the active layer.</summary>
    public readonly struct WorldTileState
    {
        internal WorldTileState(WorldTileDefinition definition, Vector2Int cell, float damage)
        {
            Definition = definition;
            Cell = cell;
            Damage = damage;
        }

        public WorldTileDefinition Definition { get; }
        public Vector2Int Cell { get; }
        public float Damage { get; }
        public float RemainingHealth => Definition == null ? 0f : Mathf.Max(0f, Definition.Health - Damage);
    }

    /// <summary>Looks up registered definitions by stable ID and live cells by world grid coordinates.</summary>
    public static class WorldTiles
    {
        /// <summary>Returns registered SLA tiles in stable ID order, with their owner and local index.</summary>
        public static IReadOnlyList<WorldTileDefinition> GetDefinitions() => TileRuntime.GetDefinitions();
        public static bool TryGetDefinition(string id, out WorldTileDefinition definition) =>
            TileRuntime.TryGetDefinition(id, out definition);

        public static bool TryGetAt(Vector2Int cell, out WorldTileState state) => TileRuntime.TryGetAt(cell, out state);
        public static bool TryGetDefinition(ushort blockIndex, out WorldTileDefinition definition) =>
            TileRuntime.TryGetSlot(blockIndex, out definition);

        public static bool TryGetBlockIndex(string id, out ushort index)
        {
            bool found = TileRuntime.TryGetDefinition(id, out var definition);
            index = found ? definition.BlockIndex : (ushort)0;
            return found;
        }

        /// <summary>Reads the live block handle for a cell, including stock blocks and local SLA handles.</summary>
        public static bool TryGetBlockIndex(Vector2Int cell, out ushort index) => TileRuntime.TryReadBlock(cell, out index);

        /// <summary>Reads a structure's background block handle. An explicitly cleared cell returns zero.</summary>
        public static bool TryGetBackgroundBlockIndex(Vector2Int cell, out ushort index) =>
            TileRuntime.TryReadBackground(cell, out index);

        /// <summary>Writes a stock block or a local SLA handle on the authority. Deferred writes repaint together.</summary>
        public static bool TrySetBlock(Vector2Int cell, ushort index, out string error, bool refresh = true) =>
            TileRuntime.TryWriteBlock(cell, index, refresh, out error);

        /// <summary>Repaints dirty chunks once each. The world update also flushes pending edits.</summary>
        public static int FlushBlockUpdates() => TileRuntime.FlushBlockUpdates();

        /// <summary>Writes a batch and refreshes each affected chunk once. Returns the accepted cell count.</summary>
        public static int SetBlocks(IEnumerable<(Vector2Int Cell, ushort Index)> changes,
            out IReadOnlyList<(Vector2Int Cell, string Error)> errors)
        {
            if (changes == null) throw new ArgumentNullException(nameof(changes));
            var failed = new List<(Vector2Int, string)>();
            int count = 0;
            try
            {
                foreach (var change in changes)
                {
                    if (TrySetBlock(change.Cell, change.Index, out string error, refresh: false)) count++;
                    else failed.Add((change.Cell, error));
                }
            }
            finally { FlushBlockUpdates(); }
            errors = failed.AsReadOnly();
            return count;
        }
    }

    internal sealed class TileGeneration
    {
        internal readonly int Groups;
        internal readonly float? GroupsPerChunk;
        internal readonly int Cells;
        internal readonly int Replace;
        internal readonly int[] Layers;
        internal readonly WorldTilePattern Pattern;
        internal readonly WorldTileRegion Region;

        internal TileGeneration(WorldTilePattern pattern, WorldTileRegion region, int groups, int cells, int replace, int[] layers,
            float? groupsPerChunk = null)
        {
            Pattern = pattern;
            Region = region;
            Groups = groups;
            GroupsPerChunk = groupsPerChunk;
            Cells = cells;
            Replace = replace;
            Layers = layers;
        }
    }
}
