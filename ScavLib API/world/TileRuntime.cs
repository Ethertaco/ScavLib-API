using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScavLib.compat.casmp;
using ScavLib.util;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace ScavLib.world
{
    internal static partial class TileRuntime
    {
        // Together encodes native chunk cells as bytes. A local index must never enter that array.
        private const int FirstLocalIndex = 256;
        private const int LastReservedIndex = 4095;
        internal const int PageSize = 96;
        private static readonly Dictionary<string, WorldTileDefinition> Definitions =
            new Dictionary<string, WorldTileDefinition>(StringComparer.Ordinal);
        private static readonly Dictionary<ushort, WorldTileDefinition> LocalSlots = new Dictionary<ushort, WorldTileDefinition>();
        private static int _nextIndex = FirstLocalIndex;
        private static int _assetCount;
        private static readonly Dictionary<Vector2Int, TileCell> Cells = new Dictionary<Vector2Int, TileCell>();
        private static readonly Dictionary<Vector2Int, HashSet<Vector2Int>> ByChunk = new Dictionary<Vector2Int, HashSet<Vector2Int>>();
        private static readonly SortedDictionary<long, Vector2Int> Changes = new SortedDictionary<long, Vector2Int>();
        private static readonly Dictionary<Vector2Int, BlockDamage> Cracks = new Dictionary<Vector2Int, BlockDamage>();
        private static readonly Dictionary<string, bool> Footsteps = new Dictionary<string, bool>(StringComparer.Ordinal);
        private static readonly Dictionary<int, Tile> EmptySlots = new Dictionary<int, Tile>();
        private static readonly HashSet<Vector2Int> DirtyChunks = new HashSet<Vector2Int>();
        private static WorldGeneration _world;
        private static WorldGeneration _saveWorld;
        private static TileSnapshot _save;
        private static bool _writingNative;
        private static int _depth;
        private static long _revision;

        internal static bool Available { get; set; }
        internal static bool IsAuthority => !TogetherSession.IsRemoteClient;
        internal static bool Ready => _world != null && _world == WorldGeneration.world && _world.worldExists && !_world.generatingWorld;
        internal static bool HasDefinitions => Definitions.Count != 0;
        // The full build extends the native table with seven blocks unavailable in the demo.
        internal static int NativeTileCount { get; } = AccessTools.Field(typeof(BlockInfo), "hot") == null ? 36 : 43;

        internal static bool ValidKey(string value) => !string.IsNullOrEmpty(value) && value.Length <= 128 &&
            value.All(ch => (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') ||
                (ch >= '0' && ch <= '9') || ch == '.' || ch == '_' || ch == '-');

        internal static bool HasFootsteps(string name)
        {
            if (!ValidKey(name)) return false;
            if (!Footsteps.TryGetValue(name, out bool exists))
                Footsteps.Add(name, exists = Resources.LoadAll<AudioClip>("Sounds/footstep/" + name + "/").Length != 0);
            return exists;
        }

        internal static bool ValidLocalIndex(ushort index) => index >= FirstLocalIndex && index <= LastReservedIndex;

        internal static (string Code, string Path, string Message) Register(WorldTileDefinition value,
            ushort? requestedIndex, out WorldTileDefinition registered)
        {
            registered = null;
            if (Definitions.ContainsKey(value.Id)) return ("IdConflict", "id", PlaceableObjectBuilder.OccupiedIdMessage(value.Id));
            if (requestedIndex.HasValue && TryGetSlot(requestedIndex.Value, out var occupied))
                return ("BlockIndexConflict", "blockIndex", $"Block index {requestedIndex.Value} is already used by '{occupied.Id}'.");
            while (_nextIndex <= ushort.MaxValue && LocalSlots.ContainsKey((ushort)_nextIndex)) _nextIndex++;
            int index = requestedIndex.HasValue ? requestedIndex.Value : _nextIndex;
            if (index > ushort.MaxValue) return ("BlockIndexExhausted", "blockIndex", "No local terrain slots remain.");
            value.Index = (ushort)index;
            var tile = ScriptableObject.CreateInstance<Tile>();
            tile.name = value.Id;
            tile.sprite = value.Sprite;
            tile.color = value.Tint;
            tile.colliderType = value.Collider;
            tile.flags = TileFlags.LockColor;
            value.Tile = tile;
            Definitions.Add(value.Id, value);
            LocalSlots.Add(value.Index, value);
            _assetCount = Math.Max(_assetCount, index + 1);
            registered = value;
            if (Ready)
            {
                EnsureAssets(_world);
                foreach (var entry in Cells.Where(entry => entry.Value.Id == value.Id))
                {
                    Paint(entry.Key);
                    UpdateCrack(entry.Key, entry.Value);
                }
                foreach (var entry in Cells.Where(entry => entry.Value.BackgroundId == value.Id))
                    PaintBackground(entry.Key, entry.Value);
            }
            return default;
        }

        internal static void RemoveRoomDefinition(WorldTileDefinition definition)
        {
            if (!Definitions.TryGetValue(definition.Id, out var current) || !ReferenceEquals(current, definition)) return;
            Definitions.Remove(definition.Id);
            LocalSlots.Remove(definition.Index);
            _nextIndex = Math.Min(_nextIndex, definition.Index);
            if (_world && _world.tiles != null && definition.Index < _world.tiles.Length &&
                _world.tiles[definition.Index] == definition.Tile)
                _world.tiles[definition.Index] = EmptyTile(definition.Index);
            if (Ready)
                foreach (var entry in Cells.Where(entry => entry.Value.Id == definition.Id))
                {
                    Paint(entry.Key);
                    UpdateCrack(entry.Key, entry.Value);
                }
            if (Ready)
                foreach (var entry in Cells.Where(entry => entry.Value.BackgroundId == definition.Id))
                    PaintBackground(entry.Key, entry.Value);
            ForgetBackgroundTile(definition.Tile);
            UnityEngine.Object.Destroy(definition.Tile);
        }

        private static Tile EmptyTile(int index)
        {
            if (!EmptySlots.TryGetValue(index, out var empty))
            {
                empty = ScriptableObject.CreateInstance<Tile>();
                empty.name = "SLA unused terrain slot " + index;
                EmptySlots.Add(index, empty);
            }
            return empty;
        }

        internal static bool TryGetDefinition(string id, out WorldTileDefinition definition)
        {
            definition = null;
            return id != null && Definitions.TryGetValue(id, out definition);
        }

        internal static IReadOnlyList<WorldTileDefinition> GetDefinitions() =>
            Definitions.Values.OrderBy(value => value.Id, StringComparer.Ordinal).ToArray();

        internal static bool TryGetSlot(ushort index, out WorldTileDefinition definition) =>
            LocalSlots.TryGetValue(index, out definition);

        internal static bool IsSolid(ushort block) =>
            block != 0 && (!TryGetSlot(block, out var custom) || custom.Collider != Tile.ColliderType.None);

        private static bool InBounds(WorldGeneration world, Vector2Int cell) => cell.x > 0 && cell.y > 0 &&
            cell.x < world.width - 1 && cell.y < world.height - 1;

        internal static bool TryGetAt(Vector2Int cell, out WorldTileState state)
        {
            state = default;
            if (!Ready || !Cells.TryGetValue(cell, out var row) || !TryGetDefinition(row.Id, out var definition)) return false;
            state = new WorldTileState(definition, cell, row.Damage);
            return true;
        }

        internal static bool TryGetVisibleIndex(WorldGeneration world, Vector2Int pos, out ushort index)
        {
            index = 0;
            if (_world != world || !Cells.TryGetValue(pos, out var row) || !Ready) return false;
            if (TryGetDefinition(row.Id, out var definition)) { index = definition.Index; return true; }
            if (!row.Base.HasValue) return false;
            index = row.Base.Value;
            return true;
        }

        internal static void EnsureAssets(WorldGeneration world)
        {
            if (!HasDefinitions || world.tiles == null) return;
            int first = world.tiles.Length;
            if (first < _assetCount) Array.Resize(ref world.tiles, _assetCount);
            for (int index = first; index < _assetCount; index++)
            {
                if (LocalSlots.ContainsKey((ushort)index)) continue;
                // Native structure generation indexes every asset, including unused slots.
                world.tiles[index] = EmptyTile(index);
            }
            foreach (var definition in LocalSlots.Values) world.tiles[definition.Index] = definition.Tile;
            if (world.tileColors != null && world.tileColors.Length < _assetCount) Array.Resize(ref world.tileColors, _assetCount);
            if (world.tileColors != null)
                foreach (var definition in LocalSlots.Values) world.tileColors[definition.Index] = definition.Tint;
        }

        internal static bool TryReadBlock(Vector2Int cell, out ushort index)
        {
            index = 0;
            if (!Ready || cell.x < 0 || cell.y < 0 || cell.x >= _world.width || cell.y >= _world.height) return false;
            index = _world.GetBlock(cell);
            return true;
        }

        internal static bool TryWriteBlock(Vector2Int cell, ushort index, bool refresh, out string error)
        {
            if (!IsAuthority) { error = "The Together host edits terrain."; return false; }
            if (!Ready) { error = "Wait until the layer finishes loading."; return false; }
            if (!InBounds(_world, cell)) { error = "Choose an interior grid cell."; return false; }
            bool custom = TryGetSlot(index, out var definition);
            if (!custom && index >= NativeTileCount)
            {
                error = "Choose a stock block or a registered SLA local index.";
                return false;
            }

            var chunk = ChunkOf(cell);
            if (_world.GetBlock(cell) != index)
            {
                if (custom) Place(definition, cell);
                else
                {
                    ClearNativeDamage(cell);
                    Set(cell, new TileCell { Base = index }, writeNative: true);
                }
                DirtyChunks.Add(chunk);
            }
            if (refresh && DirtyChunks.Contains(chunk)) RefreshChunk(chunk);
            error = null;
            return true;
        }

        internal static int FlushBlockUpdates()
        {
            if (!Ready || !IsAuthority || DirtyChunks.Count == 0) return 0;
            var chunks = DirtyChunks.OrderBy(chunk => chunk.y).ThenBy(chunk => chunk.x).ToArray();
            int refreshed = 0;
            foreach (var chunk in chunks)
            {
                if (!DirtyChunks.Contains(chunk)) continue;
                RefreshChunk(chunk);
                refreshed++;
            }
            return refreshed;
        }

        internal static bool TryPlace(WorldTileDefinition definition, Vector2Int cell, bool replace, out string error)
        {
            if (!IsAuthority) { error = "The Together host places world tiles."; return false; }
            if (!Ready && WorldGeneration.world != null) UpdateWorld(WorldGeneration.world);
            if (!Ready) { error = "Wait until the layer finishes loading."; return false; }
            if (!InBounds(_world, cell)) { error = "Choose an interior grid cell."; return false; }
            if (Cells.TryGetValue(cell, out var current) && current.Id == definition.Id)
            {
                error = "This definition already occupies the cell.";
                return false;
            }
            if (!replace && _world.GetBlock(cell) != 0) { error = "The cell is occupied."; return false; }
            Place(definition, cell);
            Refresh(cell);
            error = null;
            return true;
        }

        private static void Place(WorldTileDefinition definition, Vector2Int cell) =>
            Set(cell, new TileCell { Id = definition.Id, Base = definition.Fallback }, writeNative: true);

        internal static void StampStructure(IReadOnlyDictionary<Vector2Int, ushort> terrain,
            IReadOnlyDictionary<Vector2Int, ushort> backgrounds, Action placeContents)
        {
            var previous = terrain.Keys.Union(backgrounds.Keys).ToDictionary(cell => cell, cell =>
                (Row: Cells.TryGetValue(cell, out var row) ? row : null, Native: _world.GetBlock(cell)));
            var chunks = terrain.Keys.Select(ChunkOf).Distinct().OrderBy(chunk => chunk.y).ThenBy(chunk => chunk.x).ToArray();
            try
            {
                foreach (var edit in terrain)
                {
                    if (TryGetSlot(edit.Value, out var definition)) Place(definition, edit.Key);
                    else Set(edit.Key, new TileCell { Base = edit.Value }, writeNative: true);
                }
                foreach (var edit in backgrounds)
                {
                    var row = Cells.TryGetValue(edit.Key, out var before) ? before.Copy() : new TileCell();
                    row.BackgroundId = TryGetSlot(edit.Value, out var definition) ? definition.Id : null;
                    row.Background = definition?.Fallback ?? edit.Value;
                    Set(edit.Key, row, writeNative: false, preserveBackground: false);
                }
                foreach (var chunk in chunks) _world.UpdateChunk(chunk);
                placeContents();
            }
            catch
            {
                foreach (var entry in previous)
                {
                    var row = entry.Value.Row;
                    if (row?.Base.HasValue == true) Set(entry.Key, row, writeNative: true, preserveBackground: false);
                    else
                    {
                        Set(entry.Key, row ?? new TileCell(), writeNative: false, preserveBackground: false);
                        if (terrain.ContainsKey(entry.Key)) WriteNative(entry.Key, entry.Value.Native);
                    }
                }
                foreach (var chunk in chunks) _world.UpdateChunk(chunk);
                throw;
            }
        }

        internal static bool TryDamage(WorldTileDefinition definition, Vector2Int cell, float damage)
        {
            if (!IsAuthority || !TryGetAt(cell, out var state) || state.Definition != definition ||
                !PlaceableRuntime.IsFinite(damage) || damage <= 0f) return false;
            _world.DamageBlock(cell, damage);
            return true;
        }

        internal static bool TryRemove(WorldTileDefinition definition, Vector2Int cell)
        {
            if (!IsAuthority || !TryGetAt(cell, out var state) || state.Definition != definition) return false;
            Set(cell, new TileCell { Base = 0 }, writeNative: true);
            Refresh(cell);
            return true;
        }

        // Native damage goes through this route on both single-player and Together's host attack replay.
        internal static bool HandleNativeDamage(WorldGeneration world, Vector2Int cell, float damage,
            bool hitSound, bool bonusMetal, bool ignoreLoot)
        {
            if (!Ready || world != _world || !TryGetAt(cell, out var state)) return false;
            if (!IsAuthority || !PlaceableRuntime.IsFinite(damage) || damage <= 0f) return true;
            var definition = state.Definition;
            double applied = state.Damage + (double)damage * (bonusMetal && definition.Info.metallic ? 10d : 1d);
            if (hitSound)
            {
                Vector2 position = world.BlockToWorldPos(cell);
                if (definition.HitSoundAsset == null) Sound.Play(definition.Info.hitsound, position);
                else assets.WorldAudio.Play(definition.HitSoundAsset, position);
            }
            if (applied < definition.Health)
            {
                Set(cell, new TileCell { Id = definition.Id, Base = definition.Fallback, Damage = (float)applied }, writeNative: false);
                return true;
            }
            Set(cell, new TileCell { Base = 0 }, writeNative: true);
            Refresh(cell);
            if (!ignoreLoot) SpawnDrops(definition, world.BlockToWorldPos(cell));
            try { definition.OnBreak?.Invoke(new WorldTileState(definition, cell, definition.Health)); }
            catch (Exception ex) { ScavLibPlugin.Log.LogError($"Tile '{definition.Id}' break effect failed: {ex}"); }
            return true;
        }

        private static void SpawnDrops(WorldTileDefinition definition, Vector2 position)
        {
            foreach (var drop in definition.Drops)
            {
                if (drop.Chance == 0f || (drop.Chance < 1f && UnityEngine.Random.value >= drop.Chance)) continue;
                for (int count = 0; count < drop.Count; count++)
                {
                    try
                    {
                        var spawned = GameUtil.SpawnItem(drop.Id, position);
                        if (spawned != null && spawned.TryGetComponent<Item>(out var item)) item.SetCondition(drop.Condition);
                    }
                    catch (Exception ex) { ScavLibPlugin.Log.LogError($"Tile '{definition.Id}' drop '{drop.Id}' failed: {ex}"); }
                }
            }
        }

        internal static bool ObserveNativeWrite(WorldGeneration world, Vector2Int position, ref ushort block)
        {
            if (!Ready || world != _world || _writingNative || !IsAuthority || !InBounds(world, position)) return false;
            if (TryGetSlot(block, out var definition))
            {
                block = definition.Fallback;
                if (Cells.TryGetValue(position, out var occupied) && occupied.Id == definition.Id) return true;
                Set(position, new TileCell { Id = definition.Id, Base = block }, writeNative: false);
                return true;
            }
            if (!Cells.TryGetValue(position, out var prior) || (prior.Id == null && prior.Base == block)) return false;
            Set(position, new TileCell { Base = block < NativeTileCount ? block : (ushort?)null }, writeNative: false);
            return true;
        }

        internal static void RestoreVisuals(WorldGeneration world, Vector2Int chunk)
        {
            if (!Ready || world != _world || !ByChunk.TryGetValue(chunk, out var entries)) return;
            foreach (var position in entries) Paint(position);
        }

        internal static bool Paint(Vector2Int position)
        {
            if (!_world || !TryGetVisibleIndex(_world, position, out ushort slot)) return false;
            var tilemap = _world.GetClosestChunk(position);
            int size = WorldGeneration.CHUNKSIZE;
            var local = new Vector3Int(position.x % size - size / 2, position.y % size - size / 2, 0);
            tilemap.SetTile(local, _world.tiles[slot]);
            return true;
        }

        private static void Refresh(Vector2Int cell) => RefreshChunk(ChunkOf(cell));

        private static void RefreshChunk(Vector2Int chunk)
        {
            var world = _world;
            bool pending = DirtyChunks.Remove(chunk);
            try { world.UpdateChunk(chunk); }
            catch
            {
                if (pending && Ready && world == _world) DirtyChunks.Add(chunk);
                throw;
            }
        }

        private static Vector2Int ChunkOf(Vector2Int position) =>
            new Vector2Int(position.x / WorldGeneration.CHUNKSIZE, position.y / WorldGeneration.CHUNKSIZE);

        private static void Set(Vector2Int position, TileCell row, bool writeNative, bool preserveBackground = true)
        {
            if (Cells.TryGetValue(position, out var previous) && previous.Revision > 0) Changes.Remove(previous.Revision);
            if (preserveBackground && previous != null)
            {
                row.Background = previous.Background;
                row.BackgroundId = previous.BackgroundId;
            }
            if (previous?.Id != row.Id) ClearNativeDamage(position);
            row.X = position.x;
            row.Y = position.y;
            Cells[position] = row;
            var chunk = ChunkOf(position);
            if (!ByChunk.TryGetValue(chunk, out var entries)) ByChunk.Add(chunk, entries = new HashSet<Vector2Int>());
            if (row.Base.HasValue) entries.Add(position);
            else if (entries.Remove(position) && entries.Count == 0) ByChunk.Remove(chunk);
            if (IsAuthority)
            {
                row.Revision = ++_revision;
                Changes.Add(row.Revision, position);
            }
            if (writeNative && row.Base.HasValue)
                WriteNative(position, row.Base.Value);
            UpdateCrack(position, row);
            if (previous?.Background != row.Background || previous?.BackgroundId != row.BackgroundId)
                PaintBackground(position, row);
        }

        private static void ClearNativeDamage(Vector2Int position)
        {
            if (!(_world.GetBlockDamage(position) is BlockDamage native)) return;
            native.DestroySprite();
            _world.blockDamages.Remove(native);
        }

        private static void WriteNative(Vector2Int position, ushort block)
        {
            _writingNative = true;
            try { _world.SetBlockNoUpdate(position, block); }
            finally { _writingNative = false; }
        }

        private static void UpdateCrack(Vector2Int position, TileCell row)
        {
            if (row.Damage <= 0f || !TryGetDefinition(row.Id, out _))
            {
                if (Cracks.TryGetValue(position, out var previous)) { previous.DestroySprite(); Cracks.Remove(position); }
                return;
            }
            if (!Cracks.TryGetValue(position, out var crack))
                Cracks.Add(position, crack = new BlockDamage { pos = position });
            crack.damage = row.Damage;
            crack.UpdateSprite();
        }

        internal static void UpdateWorld(WorldGeneration world)
        {
            if (world == null || world != WorldGeneration.world) return;
            if (world.generatingWorld || !world.worldExists)
            {
                if (_world != null) Reset();
                return;
            }
            if (_world == world && _depth == world.biomeDepth) { FlushBlockUpdates(); return; }
            Reset();
            _world = world;
            _depth = world.biomeDepth;
            EnsureAssets(world);
            if (!IsAuthority) return;
            var changed = new HashSet<Vector2Int>();
            if (_saveWorld == world && _save != null && _save.Depth == _depth)
            {
                var saved = _save;
                _saveWorld = null;
                _save = null;
                ApplyRows(saved.Rows, changed);
                NativeFluidRuntime.Restore(saved.Fluids);
            }
            else if (HasDefinitions) Generate(changed);
            foreach (var chunk in changed) world.UpdateChunk(chunk);
        }

        internal static void Reset()
        {
            ResetBackground();
            NativeFluidRuntime.Reset();
            foreach (var crack in Cracks.Values) crack.DestroySprite();
            Cracks.Clear();
            Cells.Clear();
            ByChunk.Clear();
            Changes.Clear();
            DirtyChunks.Clear();
            _revision = 0;
            _world = null;
            TogetherTiles.Reset();
        }

        internal static JObject CaptureForSave(int depth, bool isWorldCheckpoint = false)
        {
            if (!Ready || !IsAuthority || _depth != depth || (!isWorldCheckpoint && !TogetherWorldSave.WritesWorldFile)) return null;
            var fluids = NativeFluidRuntime.Capture();
            if (!HasDefinitions && Cells.Count == 0 && fluids.Count == 0) return null;
            return Pack(Cells.Values.Where(row => row.Base.HasValue || row.Background.HasValue)
                .OrderBy(row => row.X).ThenBy(row => row.Y), 0, fluids.Count == 0 ? null : fluids);
        }

        internal static void StageSave(WorldGeneration world, JToken data)
        {
            _saveWorld = world;
            _save = Decode(data);
        }

        internal static JObject CapturePage(long after)
        {
            if (!Ready || !IsAuthority || after < 0 || after > _revision || after == _revision) return new JObject();
            var page = Changes.Where(pair => pair.Key > after).Take(PageSize).ToArray();
            return Pack(page.Select(pair => Cells[pair.Value]), page.Last().Key);
        }

        private static JObject Pack(IEnumerable<TileCell> rows, long revision, JArray fluids = null) => JObject.FromObject(new TileSnapshot
        {
            Version = 1, Depth = _depth, Revision = revision, Rows = rows.ToArray(), Fluids = fluids
        });

        internal static long ApplyPage(JToken data, long revision)
        {
            if (!Ready || IsAuthority) return revision;
            var snapshot = Decode(data);
            if (snapshot == null || snapshot.Depth != _depth || snapshot.Revision <= revision || snapshot.Rows.Length > PageSize) return revision;
            var changed = new HashSet<Vector2Int>();
            ApplyRows(snapshot.Rows, changed);
            foreach (var chunk in changed) _world.UpdateChunk(chunk);
            return snapshot.Revision;
        }

        private static void ApplyRows(IEnumerable<TileCell> rows, HashSet<Vector2Int> changed)
        {
            foreach (var row in rows)
            {
                if (row == null || !PlaceableRuntime.IsFinite(row.Damage) || row.Damage < 0 ||
                    (row.Base.HasValue && row.Base.Value >= NativeTileCount) ||
                    (row.Id != null && (!row.Base.HasValue || !ValidQualifiedId(row.Id))) ||
                    (row.Background.HasValue && row.Background.Value >= NativeTileCount) ||
                    (row.BackgroundId != null && (!row.Background.HasValue || !ValidQualifiedId(row.BackgroundId)))) continue;
                var position = new Vector2Int(row.X, row.Y);
                if (!InBounds(_world, position)) continue;
                if (TryGetDefinition(row.Id, out var definition) && row.Damage >= definition.Health) row.Damage = 0f;
                bool repaint = row.Base.HasValue && (!Cells.TryGetValue(position, out var previous) ||
                    previous.Id != row.Id || previous.Base != row.Base);
                Set(position, row, writeNative: repaint, preserveBackground: false);
                if (repaint) changed.Add(ChunkOf(position));
            }
        }

        private static bool ValidQualifiedId(string id)
        {
            int colon = id.IndexOf(':');
            return colon > 0 && ValidKey(id.Substring(0, colon)) && ValidKey(id.Substring(colon + 1));
        }

        private static TileSnapshot Decode(JToken data)
        {
            if (!(data is JObject value) || value["Version"] == null) return null;
            try
            {
                var snapshot = value.ToObject<TileSnapshot>();
                return snapshot.Version == 1 && snapshot.Rows != null ? snapshot : null;
            }
            catch (JsonException ex)
            {
                ScavLibPlugin.Log.LogWarning($"Invalid SLA terrain state: {ex.Message}");
                return null;
            }
        }

        private sealed class TileSnapshot
        {
            public int Version;
            public int Depth;
            public long Revision;
            public TileCell[] Rows;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public JArray Fluids;
        }

        private sealed class TileCell
        {
            public int X;
            public int Y;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public string Id;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public ushort? Base;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public ushort? Background;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public string BackgroundId;
            [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
            public float Damage;
            [JsonIgnore]
            public long Revision;
            internal TileCell Copy() => (TileCell)MemberwiseClone();
        }
    }
}
