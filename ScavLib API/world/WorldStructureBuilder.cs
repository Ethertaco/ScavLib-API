using System;
using System.Collections.Generic;
using System.Linq;
using ScavLib.content;
using ScavLib.util;
using UnityEngine;

namespace ScavLib.world
{
    public enum StructureRotation { None, Clockwise90, HalfTurn, CounterClockwise90 }
    public enum StructurePlacement { EmptyFootprint, ReplaceTerrain }

    /// <summary>Defines a structure using terrain rows and sockets on a local grid.</summary>
    public sealed class WorldStructureBuilder
    {
        internal const int MaxSide = 64;
        internal const int MaxSockets = 32;
        internal const int MaxSpawnCount = 64;
        internal const int MaxDepthRules = 128;
        private readonly string _id;
        private readonly string _owner;
        private string[] _rows = Array.Empty<string>();
        private string[] _backgroundRows, _liquidRows;
        private readonly Dictionary<char, StructureMaterial> _materials = new Dictionary<char, StructureMaterial>();
        private readonly Dictionary<char, StructureMaterial> _backgrounds = new Dictionary<char, StructureMaterial>();
        private readonly Dictionary<char, StructureLiquid> _liquids = new Dictionary<char, StructureLiquid>();
        private readonly List<StructureMount> _mounts = new List<StructureMount>();
        private readonly List<StructurePrefab> _prefabs = new List<StructurePrefab>();
        private readonly List<StructureLoot> _loot = new List<StructureLoot>();
        private StructureGeneration _generation;
        private bool _verticalFlip;
        private WorldStructureDefinition _registered;
        private (string Code, string Path, string Message)[] _importIssues = Array.Empty<(string, string, string)>();

        private WorldStructureBuilder(string id, string owner)
        {
            _id = id;
            _owner = owner;
        }

        public static WorldStructureBuilder Create(string id, string owner) => new WorldStructureBuilder(id, owner);

        internal WorldStructureBuilder WithImportIssues((string Code, string Path, string Message)[] issues)
        {
            _importIssues = issues;
            return this;
        }

        /// <summary>Reads equal-length rows from top to bottom. A dot or space leaves that cell untouched.</summary>
        public WorldStructureBuilder Layout(params string[] rows)
        {
            _rows = rows?.ToArray() ?? Array.Empty<string>();
            return this;
        }

        /// <summary>Maps a symbol to a vanilla foreground block. Block zero explicitly clears the cell.</summary>
        public WorldStructureBuilder Block(char symbol, ushort block)
        {
            _materials[symbol] = new StructureMaterial(block, null);
            return this;
        }

        /// <summary>Maps a symbol to an SLA tile using its owner-qualified ID.</summary>
        public WorldStructureBuilder Tile(char symbol, string tileId)
        {
            _materials[symbol] = new StructureMaterial(null, tileId);
            return this;
        }

        /// <summary>Sets background rows matching the foreground dimensions. Dots and spaces leave cells untouched.</summary>
        public WorldStructureBuilder BackgroundLayout(params string[] rows)
        {
            _backgroundRows = rows?.ToArray() ?? Array.Empty<string>();
            return this;
        }

        public WorldStructureBuilder BackgroundBlock(char symbol, ushort block)
        {
            _backgrounds[symbol] = new StructureMaterial(block, null);
            return this;
        }

        public WorldStructureBuilder BackgroundTile(char symbol, string tileId)
        {
            _backgrounds[symbol] = new StructureMaterial(null, tileId);
            return this;
        }

        /// <summary>Sets liquid rows matching the foreground dimensions. Dots and spaces leave cells untouched.</summary>
        public WorldStructureBuilder LiquidLayout(params string[] rows)
        {
            _liquidRows = rows?.ToArray() ?? Array.Empty<string>();
            return this;
        }

        /// <summary>Maps a symbol to a stock fluid byte. Zero clears the liquid cell.</summary>
        public WorldStructureBuilder NativeLiquid(char symbol, byte index)
        {
            if (NativeFluidRuntime.TryGetPool(index, out var pool)) return Liquid(symbol, pool.Id);
            _liquids[symbol] = new StructureLiquid(index, null, null);
            return this;
        }

        /// <summary>Maps a symbol to a registered SLA pool. Omit milliliters to use its cell capacity.</summary>
        public WorldStructureBuilder Liquid(char symbol, string worldLiquidId, float? milliliters = null)
        {
            _liquids[symbol] = new StructureLiquid(null, worldLiquidId, milliliters);
            return this;
        }

        /// <summary>Mounts an object on a support cell in local coordinates measured from the lower-left corner.</summary>
        public WorldStructureBuilder Mount(Vector2Int support, PlaceableSurface face, string placeableId) =>
            Mount(support, face, placeableId, default);

        public WorldStructureBuilder Mount(Vector2Int support, PlaceableSurface face, string placeableId, StructurePose pose)
        {
            _mounts.Add(new StructureMount(support, face, placeableId, pose));
            return this;
        }

        /// <summary>Places a registered building at the cell without requiring terrain support.</summary>
        public WorldStructureBuilder Building(Vector2Int cell, string placeableId, StructurePose pose = default,
            PlaceableSurface face = PlaceableSurface.Floor, float? health = null)
        {
            _mounts.Add(new StructureMount(cell, face, placeableId, pose, freeStanding: true, health: health));
            return this;
        }

        /// <summary>Places a stock or CUCoreLib building through its native prefab and health system.</summary>
        public WorldStructureBuilder NativeBuilding(Vector2Int cell, string resourceId, StructurePose pose = default, float? health = null)
        {
            _mounts.Add(new StructureMount(cell, PlaceableSurface.Floor, resourceId, pose, freeStanding: true, native: true, health: health));
            return this;
        }

        /// <summary>Places a Unity prefab from game resources or a registered ModAssets asset at this cell.</summary>
        /// <remarks>The placed structure recreates this pose on load and on peers with the prefab definition.</remarks>
        public WorldStructureBuilder Prefab(Vector2Int cell, string resourceId, StructurePose pose = default)
        {
            _prefabs.Add(new StructurePrefab(cell, resourceId, pose));
            return this;
        }

        /// <summary>Adds a fixed group of initial items to an open local cell.</summary>
        public WorldStructureBuilder Item(Vector2Int cell, string itemId, int count = 1, float condition = 1f) =>
            Loot(cell, 1, new StructureLootEntry(itemId, count: count, condition: condition));

        public WorldStructureBuilder Item(Vector2Int cell, string itemId, StructurePose pose, int count = 1, float condition = 1f) =>
            Loot(cell, 1, new StructureLootEntry(itemId, pose, count: count, condition: condition));

        /// <summary>Draws one weighted entry per roll. Items are spawned when the structure is placed.</summary>
        public WorldStructureBuilder Loot(Vector2Int cell, int rolls, params StructureLootEntry[] entries) =>
            Loot(cell, rolls, rolls, 1f, entries);

        /// <summary>Checks the socket's chance once, then draws between minRolls and maxRolls weighted entries.</summary>
        public WorldStructureBuilder Loot(Vector2Int cell, int minRolls, int maxRolls, float chance,
            params StructureLootEntry[] entries)
        {
            _loot.Add(new StructureLoot(cell, minRolls, maxRolls, chance, entries?.ToArray() ?? Array.Empty<StructureLootEntry>()));
            return this;
        }

        /// <summary>Places up to the requested count on eligible new layers. Depths are zero-based.</summary>
        public WorldStructureBuilder Generate(int count, StructurePlacement placement = StructurePlacement.EmptyFootprint,
            bool randomOrientation = false, params int[] depths)
        {
            _generation = new StructureGeneration(count, placement, randomOrientation, depths?.ToArray() ?? Array.Empty<int>());
            return this;
        }

        /// <summary>Sets the maximum number of structures for each listed depth. Unlisted depths generate none.</summary>
        public WorldStructureBuilder GenerateByDepth(IReadOnlyDictionary<int, int> counts,
            StructurePlacement placement = StructurePlacement.EmptyFootprint, bool randomOrientation = false)
        {
            if (counts == null) throw new ArgumentNullException(nameof(counts));
            _generation = new StructureGeneration(0, placement, randomOrientation, Array.Empty<int>(), counts);
            return this;
        }

        /// <summary>Gives generated structures an independent chance to flip vertically.</summary>
        public WorldStructureBuilder WithRandomVerticalFlip(bool enabled = true) { _verticalFlip = enabled; return this; }

        public ContentRegistrationResult RegistrationResult { get; private set; }

        public bool Register(out WorldStructureDefinition definition)
        {
            if (_registered != null) { definition = _registered; return true; }
            string owner = ContentRegistrationResult.ResolveOwner(_owner);
            var issue = Validate(owner).FirstOrDefault();
            if (issue.Message == null)
            {
                string id = owner + ":" + _id;
                var candidate = new WorldStructureDefinition(id, _rows[0].Length, _rows.Length, ReadCells(_rows, _materials),
                    ReadCells(_backgroundRows, _backgrounds), ReadCells(_liquidRows, _liquids),
                    _mounts.ToArray(), _prefabs.ToArray(), _loot.ToArray(), _generation?.WithVerticalFlip(_verticalFlip));
                if (StructureRuntime.Register(candidate)) _registered = candidate;
                else issue = ("IdConflict", "id", PlaceableObjectBuilder.OccupiedIdMessage(id));
            }
            RegistrationResult = issue.Message == null ? ContentRegistrationResult.Registered.ForContent("structure", _id, owner) :
                ContentRegistrationResult.Failed("structure", _id, owner, $"{issue.Path}: {issue.Message}", issue.Path, issue.Code);
            definition = _registered;
            return issue.Message == null;
        }

        internal ContentPreflightDefinition SnapshotForPreflight()
        {
            var snapshot = new ContentPreflightDefinition("structure", _id, _owner) { AlreadyAccepted = _registered != null };
            snapshot.WorldIssues = Validate(snapshot.Owner).ToArray();
            var cells = _registered?.Cells.Select(cell => (cell.Material, $"layout[{cell.Cell.x},{cell.Cell.y}]")) ??
                _materials.Select(entry => (entry.Value, $"legend[{entry.Key}]"));
            var mounts = (IReadOnlyList<StructureMount>)_registered?.Mounts ?? _mounts;
            var loot = (IReadOnlyList<StructureLoot>)_registered?.Loot ?? _loot;
            snapshot.WorldReferences = cells.Where(cell => cell.Item1.TileId != null)
                .Select(cell => ("tile", cell.Item1.TileId, cell.Item2))
                .Concat(_backgrounds.Where(entry => entry.Value.TileId != null)
                    .Select(entry => ("tile", entry.Value.TileId, $"background.legend[{entry.Key}]")))
                .Concat(_liquids.Where(entry => entry.Value.Id != null)
                    .Select(entry => ("worldLiquid", entry.Value.Id, $"liquids.legend[{entry.Key}]")))
                .Concat(mounts.Select((mount, i) => (Mount: mount, Index: i)).Where(entry => !entry.Mount.Native)
                    .Select(entry => ("placeable", entry.Mount.Id, $"mounts[{entry.Index}].id")))
                .Concat(loot.SelectMany((socket, i) => socket.Entries.Select((entry, j) =>
                    ("item", entry.ItemId, $"loot[{i}].entries[{j}].id"))))
                .Where(reference => ContentRegistrationResult.IsValidId(reference.Item2)).ToArray();
            return snapshot;
        }

        private static (Vector2Int Cell, T Material)[] ReadCells<T>(string[] rows, Dictionary<char, T> materials) =>
            rows == null ? Array.Empty<(Vector2Int, T)>() : (from y in Enumerable.Range(0, rows.Length)
                from x in Enumerable.Range(0, rows[0].Length)
                let marker = rows[rows.Length - 1 - y][x]
                where !IsIgnored(marker)
                select (new Vector2Int(x, y), materials[marker])).ToArray();

        private IEnumerable<(string Code, string Path, string Message)> Validate(string owner)
        {
            if (!TileRuntime.ValidKey(_id)) yield return ("InvalidId", "id", "Provide a stable ASCII ID.");
            if (!TileRuntime.ValidKey(owner)) yield return ("InvalidOwner", "owner", "Provide the registering mod's ASCII GUID.");
            if (_registered != null) yield break;
            if (_importIssues.Length != 0)
            {
                foreach (var issue in _importIssues) yield return issue;
                yield break;
            }
            int width = _rows.FirstOrDefault()?.Length ?? 0;
            if (width == 0 || width > MaxSide || _rows.Length > MaxSide)
                yield return ("InvalidLayout", "layout", "Provide between 1 and 64 cells on each side.");
            foreach (var issue in ValidateLayout(_rows, width, "layout", _materials)) yield return issue;
            foreach (var issue in ValidateLayer(_backgroundRows, width, "background", _backgrounds)) yield return issue;
            foreach (var issue in ValidateLayer(_liquidRows, width, "liquids", _liquids)) yield return issue;
            foreach (var issue in ValidateMaterials(_materials, "legend")) yield return issue;
            foreach (var issue in ValidateMaterials(_backgrounds, "background.legend")) yield return issue;
            foreach (var entry in _liquids)
            {
                string path = $"liquids.legend[{entry.Key}]";
                if (IsIgnored(entry.Key) || char.IsControl(entry.Key))
                    yield return ("ReservedSymbol", path, "Choose a visible symbol other than a dot.");
                if (entry.Value.Native is byte native ? native > NativeFluidRuntime.StockMaximum : !ValidWorldId(entry.Value.Id))
                    yield return ("InvalidLiquid", path, "Use a stock fluid byte or an owner-qualified SLA world liquid ID.");
                if (entry.Value.Amount is float amount && !(amount > 0f && amount <= 100000f))
                    yield return ("InvalidVolume", path + ".amount", "Use a positive volume up to 100000 mL.");
            }
            if (!UsesLayer(_rows) && !UsesLayer(_backgroundRows) && !UsesLayer(_liquidRows) &&
                _mounts.Count == 0 && _prefabs.Count == 0 && _loot.Count == 0)
                yield return ("EmptyStructure", "layout", "Provide terrain, a background, liquid, a mount, a prefab, or an item socket.");
            if (_mounts.Count > MaxSockets || _prefabs.Count > MaxSockets || _loot.Count > MaxSockets)
                yield return ("TooManySockets", "sockets", "Use at most 32 sockets of each kind.");
            var seats = new HashSet<(Vector2Int, PlaceableSurface)>();
            for (int i = 0; i < _mounts.Count; i++)
            {
                var mount = _mounts[i];
                if (!Inside(mount.Cell, width, _rows.Length))
                    yield return ("InvalidCell", $"mounts[{i}].cell", "Mount support must be inside the structure.");
                if (!Enum.IsDefined(typeof(PlaceableSurface), mount.Face))
                    yield return ("InvalidFace", $"mounts[{i}].face", "Choose a single mounting face.");
                if (mount.Native)
                {
                    if (string.IsNullOrWhiteSpace(mount.Id) || !WorldBuildings.TryGetPrefab(mount.Id, out var prefab) ||
                        !prefab.TryGetComponent<BuildingEntity>(out _))
                        yield return ("InvalidReference", $"mounts[{i}].id", "Choose a stock or registered native building prefab.");
                }
                else if (!ValidWorldId(mount.Id))
                    yield return ("InvalidReference", $"mounts[{i}].id", "Use an owner-qualified placeable ID.");
                if (mount.Health is float health && !(health >= .5f && health <= float.MaxValue))
                    yield return ("InvalidHealth", $"mounts[{i}].health", "Provide finite health of at least 0.5.");
                if (!seats.Add((mount.Cell, mount.Face)))
                    yield return ("DuplicateMount", $"mounts[{i}].cell", "The support face is already used by another mount.");
                foreach (var issue in mount.Pose.Validate($"mounts[{i}].pose")) yield return issue;
            }
            for (int i = 0; i < _prefabs.Count; i++)
            {
                var prefab = _prefabs[i];
                if (!Inside(prefab.Cell, width, _rows.Length))
                    yield return ("InvalidCell", $"prefabs[{i}].cell", "The prefab must be inside the structure.");
                if (!prefab.TryResolve(out _))
                    yield return ("InvalidReference", $"prefabs[{i}].id", "Use an available Unity prefab. Items and buildings have dedicated sockets.");
                foreach (var issue in prefab.Pose.Validate($"prefabs[{i}].pose")) yield return issue;
            }
            for (int i = 0; i < _loot.Count; i++)
            {
                var socket = _loot[i];
                if (!Inside(socket.Cell, width, _rows.Length))
                    yield return ("InvalidCell", $"loot[{i}].cell", "Item sockets must be inside the structure.");
                if (socket.MinRolls < 0 || socket.MaxRolls < socket.MinRolls || socket.MaxRolls > 16 ||
                    socket.Entries.Length == 0 || socket.Entries.Length > 32)
                    yield return ("InvalidLoot", $"loot[{i}]", "Use 0 to 16 rolls and 1 to 32 entries.");
                if (!(socket.Chance >= 0f && socket.Chance <= 1f))
                    yield return ("InvalidChance", $"loot[{i}].chance", "Use a probability from 0 to 1.");
                for (int j = 0; j < socket.Entries.Length; j++)
                {
                    var entry = socket.Entries[j];
                    string path = $"loot[{i}].entries[{j}]";
                    if (!ContentRegistrationResult.IsValidId(entry.ItemId))
                        yield return ("InvalidReference", path + ".id", "Provide an item ID.");
                    if (entry.Weight < 1 || entry.Weight > 10000 || entry.Count < 1 || entry.MaxCount < entry.Count || entry.MaxCount > 16 ||
                        !(entry.Condition >= 0f && entry.Condition <= 1f))
                        yield return ("InvalidLoot", path, "Use a weight of 1 to 10000, a count of 1 to 16 and condition between 0 and 1.");
                    if (!(entry.Chance >= 0f && entry.Chance <= 1f))
                        yield return ("InvalidChance", path + ".chance", "Use a probability from 0 to 1.");
                    foreach (var issue in entry.Pose.Validate(path + ".pose")) yield return issue;
                }
            }
            if (_generation != null)
                foreach (var issue in _generation.Validate()) yield return ("InvalidGeneration", issue.Path, issue.Message);
        }

        private static bool UsesLayer(string[] rows) => rows?.Any(row => row != null && row.Any(ch => !IsIgnored(ch))) == true;

        private IEnumerable<(string Code, string Path, string Message)> ValidateLayer<T>(string[] rows, int width,
            string path, Dictionary<char, T> materials)
        {
            if (rows == null && materials.Count == 0) yield break;
            if (rows == null || rows.Length != _rows.Length)
                yield return ("InvalidLayout", path + ".layout", "Use the same number of rows as the foreground layout.");
            if (rows != null)
                foreach (var issue in ValidateLayout(rows, width, path + ".layout", materials)) yield return issue;
        }

        private static IEnumerable<(string Code, string Path, string Message)> ValidateLayout<T>(string[] rows, int width,
            string path, Dictionary<char, T> materials)
        {
            for (int row = 0; row < rows.Length; row++)
            {
                if (rows[row] == null || rows[row].Length != width)
                {
                    yield return ("InvalidLayout", $"{path}[{row}]", "All layout rows must match the foreground width.");
                    continue;
                }
                for (int column = 0; column < width; column++)
                {
                    char marker = rows[row][column];
                    if (!IsIgnored(marker) && !materials.ContainsKey(marker))
                        yield return ("UnknownSymbol", $"{path}[{row}][{column}]", $"Map the symbol '{marker}' in the legend.");
                }
            }
        }

        private static IEnumerable<(string Code, string Path, string Message)> ValidateMaterials(
            Dictionary<char, StructureMaterial> materials, string field)
        {
            foreach (var entry in materials)
            {
                string path = $"{field}[{entry.Key}]";
                if (IsIgnored(entry.Key) || char.IsControl(entry.Key))
                    yield return ("ReservedSymbol", path, "Choose a visible symbol other than a dot.");
                if (entry.Value.Native is ushort native ? native >= TileRuntime.NativeTileCount : !ValidWorldId(entry.Value.TileId))
                    yield return ("InvalidMaterial", path, "Use a vanilla block ID or an owner-qualified SLA tile ID.");
            }
        }

        internal static bool Inside(Vector2Int cell, int width, int height) =>
            cell.x >= 0 && cell.y >= 0 && cell.x < width && cell.y < height;

        internal static bool ValidWorldId(string id)
        {
            int split = id?.IndexOf(':') ?? -1;
            return split > 0 && TileRuntime.ValidKey(id.Substring(0, split)) && TileRuntime.ValidKey(id.Substring(split + 1));
        }

        private static bool IsIgnored(char symbol) => symbol == '.' || symbol == ' ';
    }

    public readonly struct StructureLootEntry
    {
        public StructureLootEntry(string itemId, int weight = 1, int count = 1, float condition = 1f) :
            this(itemId, default, weight, count, condition) { }

        public StructureLootEntry(string itemId, StructurePose pose, int weight = 1, int count = 1, float condition = 1f)
            : this(itemId, pose, weight, count, condition, 1f) { }

        public StructureLootEntry WithChance(float chance) => new StructureLootEntry(ItemId, Pose, Weight, Count, Condition, chance, MaxCount);

        /// <summary>Draws an inclusive item count when this entry succeeds.</summary>
        public StructureLootEntry WithCountRange(int minimum, int maximum) =>
            new StructureLootEntry(ItemId, Pose, Weight, minimum, Condition, Chance, maximum);

        public StructureLootEntry(string itemId, StructurePose pose, int weight, int count, float condition, float spawnChance, int? maximum = null)
        {
            ItemId = itemId;
            Weight = weight;
            Count = count;
            MaxCount = maximum ?? count;
            Condition = condition;
            Pose = pose;
            Chance = spawnChance;
        }

        public string ItemId { get; }
        public int Weight { get; }
        public int Count { get; }
        public int MaxCount { get; }
        public float Condition { get; }
        public StructurePose Pose { get; }
        public float Chance { get; }
    }

    public sealed class WorldStructureDefinition
    {
        internal WorldStructureDefinition(string id, int width, int height, (Vector2Int, StructureMaterial)[] cells,
            (Vector2Int, StructureMaterial)[] backgrounds, (Vector2Int, StructureLiquid)[] liquids,
            StructureMount[] mounts, StructurePrefab[] prefabs, StructureLoot[] loot, StructureGeneration generation)
        {
            Id = id;
            Owner = id.Substring(0, id.IndexOf(':'));
            Width = width;
            Height = height;
            Cells = cells;
            Backgrounds = backgrounds;
            Liquids = liquids;
            Mounts = mounts;
            Prefabs = prefabs;
            Loot = loot;
            Generation = generation;
        }

        public string Id { get; }
        public string Owner { get; }
        public int Width { get; }
        public int Height { get; }
        internal (Vector2Int Cell, StructureMaterial Material)[] Cells { get; }
        internal (Vector2Int Cell, StructureMaterial Material)[] Backgrounds { get; }
        internal (Vector2Int Cell, StructureLiquid Liquid)[] Liquids { get; }
        internal StructureMount[] Mounts { get; }
        internal StructurePrefab[] Prefabs { get; }
        internal StructureLoot[] Loot { get; }
        internal StructureGeneration Generation { get; private set; }

        /// <summary>The generation maximum for depths without an explicit count.</summary>
        public int DefaultSpawnCount => Generation?.DefaultCount ?? 0;

        /// <summary>Returns a detached copy of the explicitly configured depth counts.</summary>
        public IReadOnlyDictionary<int, int> GetDepthSpawnCounts() =>
            Generation?.CopyDepthCounts() ?? new Dictionary<int, int>();

        /// <summary>Returns the configured maximum for a depth, or zero when no structures should generate there.</summary>
        public int GetSpawnCount(int depth)
        {
            if (depth < 0) throw new ArgumentOutOfRangeException(nameof(depth));
            return Generation?.GetCount(depth) ?? 0;
        }

        /// <summary>Replaces the spawn counts on the authority for future layer generation.</summary>
        public bool TrySetSpawnCounts(IReadOnlyDictionary<int, int> counts, out string error)
        {
            error = null;
            if (!TileRuntime.IsAuthority) error = "The Together host configures structure generation.";
            else if (counts == null) error = "generation.counts: Provide the per-depth counts.";
            if (error != null) return false;
            var update = new StructureGeneration(0, Generation?.Placement ?? StructurePlacement.EmptyFootprint,
                Generation?.RandomOrientation ?? false, Array.Empty<int>(), counts, Generation?.RandomVerticalFlip == true);
            var issue = update.Validate().FirstOrDefault();
            if (issue.Message != null)
            {
                error = $"{issue.Path}: {issue.Message}";
                return false;
            }
            Generation = update;
            return true;
        }

        /// <summary>Validates the complete footprint and its content without editing the world.</summary>
        public bool CanPlace(Vector2Int origin, out string error, StructureRotation rotation = StructureRotation.None,
            bool mirror = false, StructurePlacement placement = StructurePlacement.EmptyFootprint) =>
            StructureRuntime.CanPlace(this, origin, rotation, mirror, placement, out error);

        /// <summary>Places a structure on the authority. Origin is the lower-left cell of its rotated footprint.</summary>
        public bool TryPlace(Vector2Int origin, out PlacedStructure instance, out string error,
            StructureRotation rotation = StructureRotation.None, bool mirror = false,
            StructurePlacement placement = StructurePlacement.EmptyFootprint, int? lootSeed = null) =>
            StructureRuntime.TryPlace(this, origin, rotation, mirror, placement, lootSeed, out instance, out error);
    }

    public sealed class PlacedStructure
    {
        internal PlacedStructure(string id, string definitionId, RectInt bounds, StructureRotation rotation, bool mirrored,
            IEnumerable<string> mounts)
        {
            InstanceId = id;
            DefinitionId = definitionId;
            Bounds = bounds;
            Rotation = rotation;
            Mirrored = mirrored;
            MountIds = Array.AsReadOnly(mounts.ToArray());
        }

        public string InstanceId { get; }
        public string DefinitionId { get; }
        public RectInt Bounds { get; }
        public StructureRotation Rotation { get; }
        public bool Mirrored { get; }
        public IReadOnlyList<string> MountIds { get; }
    }

    public static class WorldStructures
    {
        /// <summary>Returns a snapshot of registered definitions in stable ID order.</summary>
        public static IReadOnlyList<WorldStructureDefinition> GetDefinitions() => StructureRuntime.GetDefinitions();
        public static bool TryGetDefinition(string id, out WorldStructureDefinition definition) =>
            StructureRuntime.TryGetDefinition(id, out definition);
        public static bool TryGetInstance(string id, out PlacedStructure instance) =>
            StructureRuntime.TryGetInstance(id, out instance);
        public static IReadOnlyList<PlacedStructure> GetPlaced() => StructureRuntime.GetPlaced();
    }

    internal readonly struct StructureMaterial
    {
        internal readonly ushort? Native;
        internal readonly string TileId;
        internal StructureMaterial(ushort? native, string tileId) { Native = native; TileId = tileId; }
    }

    internal readonly struct StructureMount
    {
        internal readonly Vector2Int Cell;
        internal readonly PlaceableSurface Face;
        internal readonly string Id;
        internal readonly StructurePose Pose;
        internal readonly bool FreeStanding;
        internal readonly bool Native;
        internal readonly float? Health;
        internal StructureMount(Vector2Int cell, PlaceableSurface face, string id, StructurePose pose,
            bool freeStanding = false, bool native = false, float? health = null)
        { Cell = cell; Face = face; Id = id; Pose = pose; FreeStanding = freeStanding; Native = native; Health = health; }
    }

    internal readonly struct StructureLiquid
    {
        internal readonly byte? Native;
        internal readonly string Id;
        internal readonly float? Amount;
        internal StructureLiquid(byte? native, string id, float? amount) { Native = native; Id = id; Amount = amount; }
    }

    internal readonly struct StructurePrefab
    {
        internal readonly Vector2Int Cell;
        internal readonly string Id;
        internal readonly StructurePose Pose;

        internal StructurePrefab(Vector2Int cell, string id, StructurePose pose)
        { Cell = cell; Id = id; Pose = pose; }

        internal bool TryResolve(out GameObject prefab) =>
            GameUtil.TryGetPrefab(Id, out prefab) && !prefab.GetComponent<Item>() && !prefab.GetComponent<BuildingEntity>();
    }

    internal readonly struct StructureLoot
    {
        internal readonly Vector2Int Cell;
        internal readonly int MinRolls, MaxRolls;
        internal readonly float Chance;
        internal readonly StructureLootEntry[] Entries;
        internal StructureLoot(Vector2Int cell, int minRolls, int maxRolls, float chance, StructureLootEntry[] entries)
        { Cell = cell; MinRolls = minRolls; MaxRolls = maxRolls; Chance = chance; Entries = entries; }
    }

    internal sealed class StructureGeneration
    {
        internal readonly StructurePlacement Placement;
        internal readonly bool RandomOrientation;
        internal readonly bool RandomVerticalFlip;
        private readonly int _count;
        private readonly int[] _depths;
        private readonly Dictionary<int, int> _counts;

        internal StructureGeneration(int count, StructurePlacement placement, bool randomOrientation, int[] depths,
            IReadOnlyDictionary<int, int> counts = null, bool randomVerticalFlip = false)
        {
            _count = count;
            Placement = placement;
            RandomOrientation = randomOrientation;
            RandomVerticalFlip = randomVerticalFlip;
            _depths = depths;
            _counts = counts?.ToDictionary(pair => pair.Key, pair => pair.Value);
        }

        internal StructureGeneration WithVerticalFlip(bool enabled) =>
            new StructureGeneration(_count, Placement, RandomOrientation, _depths, _counts, enabled);

        internal int GetCount(int depth) => _counts != null ? (_counts.TryGetValue(depth, out int count) ? count : 0) :
            (_depths.Length == 0 || _depths.Contains(depth) ? _count : 0);

        internal int DefaultCount => _counts == null && _depths.Length == 0 ? _count : 0;

        internal IReadOnlyDictionary<int, int> CopyDepthCounts() => _counts != null ? new Dictionary<int, int>(_counts) :
            _depths.Distinct().ToDictionary(depth => depth, _ => _count);

        internal IEnumerable<(string Path, string Message)> Validate()
        {
            if (!Enum.IsDefined(typeof(StructurePlacement), Placement))
                yield return ("generation.placement", "Choose a supported placement mode.");
            if (_counts == null)
            {
                if (_count < 1 || _count > WorldStructureBuilder.MaxSpawnCount)
                    yield return ("generation.count", "Use 1 to 64 structures per eligible layer.");
                for (int index = 0; index < _depths.Length; index++)
                    if (_depths[index] < 0) yield return ($"generation.depths[{index}]", "Use a zero-based depth.");
                yield break;
            }
            if (_counts.Count > WorldStructureBuilder.MaxDepthRules)
                yield return ("generation.counts", "List at most 128 depths.");
            foreach (var pair in _counts.OrderBy(entry => entry.Key))
                if (pair.Key < 0 || pair.Value < 0 || pair.Value > WorldStructureBuilder.MaxSpawnCount)
                    yield return ($"generation.counts[{pair.Key}]", "Use a zero-based depth and a count from 0 to 64.");
        }
    }
}
