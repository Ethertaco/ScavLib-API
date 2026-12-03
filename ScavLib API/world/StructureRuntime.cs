using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScavLib.compat.casmp;
using ScavLib.compat.ccl;
using ScavLib.content;
using ScavLib.util;
using UnityEngine;

namespace ScavLib.world
{
    internal static class StructureRuntime
    {
        private const int PageSize = 16;
        private static readonly Dictionary<string, WorldStructureDefinition> Definitions =
            new Dictionary<string, WorldStructureDefinition>(StringComparer.Ordinal);
        private static readonly Dictionary<string, PlacedStructure> Instances =
            new Dictionary<string, PlacedStructure>(StringComparer.Ordinal);
        private static readonly List<PlacedStructure> Order = new List<PlacedStructure>();
        private static readonly Dictionary<string, List<StructureGroundLoot>> GroundLoot =
            new Dictionary<string, List<StructureGroundLoot>>(StringComparer.Ordinal);
        private static readonly Dictionary<string, List<(string Resource, BuildingEntity Building)>> NativeBuildings =
            new Dictionary<string, List<(string, BuildingEntity)>>(StringComparer.Ordinal);
        private static readonly Dictionary<ushort, NativeBuildingRow> PendingNative = new Dictionary<ushort, NativeBuildingRow>();
        private static readonly List<GameObject> SpawnedPrefabs = new List<GameObject>();
        private static WorldGeneration _world;
        private static WorldGeneration _saveWorld;
        private static StructureSnapshot _save;
        private static bool _placing;
        private static int _depth;

        internal static bool Ready => TileRuntime.Ready && _world != null && _world == WorldGeneration.world;

        internal static bool Register(WorldStructureDefinition definition)
        {
            if (Definitions.ContainsKey(definition.Id)) return false;
            Definitions.Add(definition.Id, definition);
            return true;
        }

        internal static bool TryGetDefinition(string id, out WorldStructureDefinition definition)
        {
            definition = null;
            return id != null && Definitions.TryGetValue(id, out definition);
        }

        internal static IReadOnlyList<WorldStructureDefinition> GetDefinitions() =>
            Definitions.Values.OrderBy(value => value.Id, StringComparer.Ordinal).ToArray();

        internal static bool TryGetInstance(string id, out PlacedStructure instance)
        {
            instance = null;
            return Ready && id != null && Instances.TryGetValue(id, out instance);
        }

        internal static IReadOnlyList<PlacedStructure> GetPlaced() => Ready ? Order.ToArray() : Array.Empty<PlacedStructure>();

        internal static bool CanPlace(WorldStructureDefinition definition, Vector2Int origin, StructureRotation rotation,
            bool mirror, StructurePlacement placement, out string error) =>
            Plan(definition, origin, rotation, mirror, placement, out _, out error);

        internal static bool TryPlace(WorldStructureDefinition definition, Vector2Int origin, StructureRotation rotation,
            bool mirror, StructurePlacement placement, int? seed, out PlacedStructure instance, out string error)
        {
            instance = null;
            if (!_placing && !Ready && WorldGeneration.world != null)
            {
                TileRuntime.UpdateWorld(WorldGeneration.world);
                UpdateWorld(WorldGeneration.world);
            }
            if (!Plan(definition, origin, rotation, mirror, placement, out var plan, out error)) return false;

            _placing = true;
            var mounted = new List<PlacedWorldObject>();
            var native = new List<(string Resource, BuildingEntity Building)>();
            var prefabs = new List<GameObject>();
            try
            {
                TileRuntime.StampStructure(plan.Terrain, plan.Backgrounds, () =>
                {
                    try
                    {
                        foreach (var socket in plan.Mounts)
                            mounted.Add(PlaceableRuntime.MountExact(socket.Definition, socket.Cell, socket.Face, socket.Pose, socket.Health));
                        foreach (var building in plan.Native)
                        {
                            var point = _world.BlockToWorldPos(building.Cell) + new Vector2(building.Pose.X, building.Pose.Y);
                            if (!SpawnNative(building.Resource, point, building.Pose.Angle, building.Pose.ScaleX,
                                building.Pose.ScaleY, building.Health, out var spawned))
                                throw new InvalidOperationException($"Could not spawn native building '{building.Resource}'.");
                            native.Add((building.Resource, spawned));
                        }
                        foreach (var socket in plan.Prefabs)
                            prefabs.Add(SpawnPrefab(socket.Cell, socket.Prefab, socket.Pose));
                        StampLiquids(plan.Liquids);
                    }
                    catch
                    {
                        foreach (var mount in mounted) mount.Remove();
                        foreach (var row in native) UnityEngine.Object.Destroy(row.Building.gameObject);
                        foreach (var prefab in prefabs) UnityEngine.Object.Destroy(prefab);
                        throw;
                    }
                });
                instance = new PlacedStructure(Guid.NewGuid().ToString("N"), definition.Id, plan.Bounds, rotation,
                    mirror, mounted.Select(mount => mount.InstanceId));
                Add(instance);
                SpawnedPrefabs.AddRange(prefabs);
                if (native.Count != 0) NativeBuildings.Add(instance.InstanceId, native);
                PlaceLoot(instance, plan.Loot, new System.Random(seed ?? Guid.NewGuid().GetHashCode()), rotation, mirror);
                return true;
            }
            catch (Exception ex)
            {
                error = $"Could not place '{definition.Id}': {ex.Message}";
                ScavLibPlugin.Log.LogError($"[ScavLib] {error}");
                return false;
            }
            finally { _placing = false; }
        }

        private static bool Plan(WorldStructureDefinition definition, Vector2Int origin, StructureRotation rotation,
            bool mirror, StructurePlacement placement, out PlacementPlan plan, out string error)
        {
            plan = null;
            if (!TileRuntime.IsAuthority) { error = "The Together host places structures."; return false; }
            if (!Ready || !PlaceableRuntime.IsReady || _placing) { error = "Wait until the layer is ready for placement."; return false; }
            if (!Enum.IsDefined(typeof(StructureRotation), rotation) || !Enum.IsDefined(typeof(StructurePlacement), placement))
            { error = "Choose a valid rotation and placement mode."; return false; }
            var bounds = GetBounds(definition, origin, rotation);
            if (!InBounds(origin, bounds.width, bounds.height))
            { error = "The entire structure must be inside the layer's playable grid."; return false; }
            if (Order.Any(instance => instance.Bounds.Overlaps(bounds)) || PlaceableRuntime.Intersects(bounds))
            { error = "The footprint overlaps an existing structure or placeable."; return false; }
            if (placement == StructurePlacement.EmptyFootprint)
            {
                foreach (var position in bounds.allPositionsWithin)
                    if (_world.GetBlock(position) != 0)
                    { error = $"The footprint contains terrain at {position}."; return false; }
            }

            var result = new PlacementPlan(bounds);
            Vector2Int Map(Vector2Int cell) => origin + Transform(cell, definition.Width, definition.Height, rotation, mirror);
            if (!PlanTerrain(definition.Cells, result.Terrain, Map, out error) ||
                !PlanTerrain(definition.Backgrounds, result.Backgrounds, Map, out error)) return false;

            ushort BlockAt(Vector2Int position) => result.Terrain.TryGetValue(position, out ushort block) ? block : _world.GetBlock(position);
            int additions = 0;
            foreach (var row in definition.Liquids)
            {
                var position = Map(row.Cell);
                if (!NativeFluidRuntime.TryRead(position, out byte oldNative))
                { error = $"The native fluid grid is unavailable at {position}."; return false; }
                byte native = row.Liquid.Native.GetValueOrDefault();
                WorldLiquidDefinition pool = null;
                float amount = 0f;
                if (row.Liquid.Id != null)
                {
                    if (!WorldLiquidRuntime.Ready || !WorldLiquidRuntime.TryGetDefinition(row.Liquid.Id, out pool))
                    { error = $"Missing world liquid '{row.Liquid.Id}' at {row.Cell}."; return false; }
                    amount = row.Liquid.Amount ?? pool.Capacity;
                    if (amount > pool.Capacity) { error = $"The pool at {row.Cell} exceeds its {pool.Capacity} mL capacity."; return false; }
                }
                bool occupied = WorldLiquidRuntime.ContainsCell(position);
                if (native != 0 || pool != null)
                {
                    if (BlockAt(position) != 0) { error = $"The liquid cell at {position} contains terrain."; return false; }
                    if (placement == StructurePlacement.EmptyFootprint && (occupied || oldNative != 0))
                    { error = $"The liquid cell at {position} already contains liquid."; return false; }
                }
                if (pool != null && !occupied) additions++;
                if (pool == null && occupied) additions--;
                result.Liquids.Add((position, native, pool, amount));
            }
            if (!WorldLiquidRuntime.HasStructureCapacity(additions))
            { error = "The structure exceeds the layer's world liquid cell limit."; return false; }
            foreach (var mount in definition.Mounts)
            {
                var position = Map(mount.Cell);
                if (mount.Native)
                {
                    if (TileRuntime.IsSolid(BlockAt(position)) || !WorldBuildings.TryGetPrefab(mount.Id, out var prefab) ||
                        !prefab.TryGetComponent<BuildingEntity>(out _))
                    { error = $"Native building '{mount.Id}' needs an open cell and an available prefab at {position}."; return false; }
                    result.Terrain[position] = 0;
                    result.Native.Add((position, mount.Id, mount.Pose.Transform(rotation, mirror, mount: false), mount.Health));
                    continue;
                }
                var face = mount.FreeStanding ? mount.Face : TransformFace(mount.Face, rotation, mirror);
                var outside = position + PlaceableRuntime.Normal(face);
                if (!PlaceableRuntime.TryGetDefinition(mount.Id, out var placed))
                { error = $"Missing placeable '{mount.Id}' at {mount.Cell}."; return false; }
                if (mount.Health.HasValue && (!placed.MaxHealth.HasValue || mount.Health.Value > placed.MaxHealth.Value))
                { error = $"Initial health for '{mount.Id}' at {position} exceeds its durability."; return false; }
                if ((placed.Surfaces & face) != face || (mount.FreeStanding
                    ? TileRuntime.IsSolid(BlockAt(position))
                    : !InBounds(outside, 1, 1) || !TileRuntime.IsSolid(BlockAt(position)) || TileRuntime.IsSolid(BlockAt(outside))))
                { error = $"Placeable '{mount.Id}' has no exposed {face} support at {position}."; return false; }
                var pose = mount.Pose.Specified || mount.FreeStanding ? mount.Pose.Transform(rotation, mirror, mount: !mount.FreeStanding) : null;
                if (pose != null && mount.FreeStanding)
                {
                    result.Terrain[position] = 0;
                    pose.FreeStanding = true;
                    pose.Angle = Mathf.DeltaAngle(0f, pose.Angle);
                }
                result.Mounts.Add((position, face, placed, pose, mount.Health));
            }

            foreach (var socket in definition.Prefabs)
            {
                var position = Map(socket.Cell);
                if (TileRuntime.IsSolid(BlockAt(position)) || !socket.TryResolve(out var prefab))
                { error = $"Prefab '{socket.Id}' needs an open cell and an available asset at {position}."; return false; }
                result.Prefabs.Add((position, prefab, socket.Pose.Transform(rotation, mirror, mount: false)));
            }

            foreach (var loot in definition.Loot)
            {
                var position = Map(loot.Cell);
                if (TileRuntime.IsSolid(BlockAt(position))) { error = $"The loot socket at {position} is blocked."; return false; }
                foreach (var entry in loot.Entries)
                    if (Item.GlobalItems?.ContainsKey(entry.ItemId) != true &&
                        Resources.Load<GameObject>(entry.ItemId)?.GetComponent<Item>() == null)
                    { error = $"Missing item '{entry.ItemId}' at {loot.Cell}."; return false; }
                result.Loot.Add((position, loot));
            }

            plan = result;
            error = null;
            return true;
        }

        private static bool PlanTerrain(IEnumerable<(Vector2Int Cell, StructureMaterial Material)> cells,
            Dictionary<Vector2Int, ushort> terrain, Func<Vector2Int, Vector2Int> map, out string error)
        {
            error = null;
            foreach (var cell in cells)
            {
                ushort index;
                if (cell.Material.Native is ushort native) index = native;
                else if (TileRuntime.TryGetDefinition(cell.Material.TileId, out var tile)) index = tile.Index;
                else { error = $"Missing tile '{cell.Material.TileId}' at {cell.Cell}."; return false; }
                terrain.Add(map(cell.Cell), index);
            }
            return true;
        }

        private static void StampLiquids(List<(Vector2Int Cell, byte Index, WorldLiquidDefinition Pool, float Amount)> liquids)
        {
            var previous = liquids.ToDictionary(row => row.Cell,
                row => (Native: NativeFluidRuntime.GetStructureCell(row.Cell), Pool: WorldLiquidRuntime.GetStructureCell(row.Cell)));
            try
            {
                foreach (var row in liquids)
                {
                    NativeFluidRuntime.Write(row.Cell, row.Index);
                    WorldLiquidRuntime.SetStructureCell(row.Cell, row.Pool?.Id, row.Amount);
                }
            }
            catch
            {
                foreach (var row in previous)
                {
                    NativeFluidRuntime.RestoreStructureCell(row.Key, row.Value.Native);
                    WorldLiquidRuntime.SetStructureCell(row.Key, row.Value.Pool.Id, row.Value.Pool.Amount);
                }
                throw;
            }
        }

        private static void PlaceLoot(PlacedStructure instance, IEnumerable<(Vector2Int Cell, StructureLoot Loot)> sockets, System.Random random,
            StructureRotation rotation, bool mirror)
        {
            foreach (var socket in sockets)
            {
                var group = socket.Loot;
                if (group.Chance < 1f && random.NextDouble() >= group.Chance) continue;
                int rolls = group.MinRolls == group.MaxRolls ? group.MinRolls : random.Next(group.MinRolls, group.MaxRolls + 1);
                var entries = socket.Loot.Entries;
                int weight = entries.Sum(entry => entry.Weight);
                for (int roll = 0; roll < rolls; roll++)
                {
                    int ticket = entries.Length == 1 ? 0 : random.Next(weight);
                    var entry = entries.First(value => (ticket -= value.Weight) < 0);
                    if (entry.Chance < 1f && random.NextDouble() >= entry.Chance) continue;
                    int count = entry.Count == entry.MaxCount ? entry.Count : random.Next(entry.Count, entry.MaxCount + 1);
                    for (int itemIndex = 0; itemIndex < count; itemIndex++)
                    {
                        try
                        {
                            var pose = entry.Pose.Specified ? entry.Pose.Transform(rotation, mirror, mount: false) : null;
                            Vector2 position = _world.BlockToWorldPos(socket.Cell);
                            if (pose != null) position += new Vector2(pose.X, pose.Y);
                            var spawned = GameUtil.SpawnItem(entry.ItemId, position, pose?.Angle ?? 0f);
                            if (spawned != null && pose != null)
                                spawned.transform.localScale = Vector3.Scale(spawned.transform.localScale,
                                    new Vector3(pose.ScaleX, pose.ScaleY, 1f));
                            if (spawned != null && spawned.TryGetComponent<Item>(out var item))
                            {
                                item.SetCondition(entry.Condition);
                                if (pose != null) TrackGroundLoot(instance, item);
                            }
                        }
                        catch (Exception ex) { ScavLibPlugin.Log.LogError($"[ScavLib] Could not spawn structure item '{entry.ItemId}': {ex}"); }
                    }
                }
            }
        }

        private static GameObject SpawnPrefab(Vector2Int cell, GameObject prefab, MountPlacement pose)
        {
            Vector2 point = _world.BlockToWorldPos(cell) + new Vector2(pose.X, pose.Y);
            var spawn = UnityEngine.Object.Instantiate(prefab, point, Quaternion.Euler(0, 0, pose.Angle));
            spawn.transform.localScale = Vector3.Scale(spawn.transform.localScale, new Vector3(pose.ScaleX, pose.ScaleY, 1));
            if (!spawn.activeSelf) spawn.SetActive(true);
            return spawn;
        }

        private static void RestorePrefabs(PlacedStructure room)
        {
            if (!Definitions.TryGetValue(room.DefinitionId, out var definition) ||
                !GetBounds(definition, room.Bounds.position, room.Rotation).Equals(room.Bounds)) return;
            foreach (var socket in definition.Prefabs)
            {
                if (!socket.TryResolve(out var prefab)) continue;
                var cell = room.Bounds.position + Transform(socket.Cell, definition.Width, definition.Height, room.Rotation, room.Mirrored);
                var pose = socket.Pose.Transform(room.Rotation, room.Mirrored, mount: false);
                try { SpawnedPrefabs.Add(SpawnPrefab(cell, prefab, pose)); }
                catch (Exception ex) { ScavLibPlugin.Log.LogWarning($"[ScavLib] Could not restore structure prefab '{socket.Id}': {ex.Message}"); }
            }
        }

        private static bool SpawnNative(string resource, Vector2 point, float angle, float xScale, float yScale,
            float? health, out BuildingEntity instance)
        {
            if (!WorldBuildings.TrySpawnNative(resource, point, angle, out instance)) return false;
            instance.transform.localScale = Vector3.Scale(instance.transform.localScale, new Vector3(xScale, yScale, 1f));
            SeatNative(instance, point, angle);
            if (health.HasValue) instance.health = health.Value;
            TogetherPlaceables.RegisterNativeBuilding(instance.gameObject);
            return true;
        }

        private static void SeatNative(BuildingEntity building, Vector2 point, float angle)
        {
            building.requireGround = false;
            // Native buildings switch visible rigid bodies back to dynamic unless this flag is set.
            building.ignoreBodyOptimize = true;
            if (building.TryGetComponent<Rigidbody2D>(out var body))
            {
                body.bodyType = RigidbodyType2D.Static;
                body.position = point;
                body.rotation = angle;
            }
            building.transform.SetPositionAndRotation(point, Quaternion.Euler(0f, 0f, angle));
        }

        private static NativeBuildingRow[] CaptureNative(PlacedStructure room, bool network) =>
            NativeBuildings.TryGetValue(room.InstanceId, out var buildings)
                ? buildings.Where(row => row.Building && row.Building.health >= .5f).Select(row =>
                {
                    var transform = row.Building.transform;
                    WorldBuildings.TryGetPrefab(row.Resource, out var prefab);
                    var scale = prefab ? prefab.transform.localScale : Vector3.one;
                    return new NativeBuildingRow
                    {
                        Resource = row.Resource, X = transform.position.x, Y = transform.position.y,
                        Angle = transform.eulerAngles.z, Health = row.Building.health,
                        NetId = network ? TogetherPlaceables.NativeBuildingId(row.Building) : null,
                        ScaleX = transform.localScale.x / scale.x, ScaleY = transform.localScale.y / scale.y
                    };
                }).ToArray() : null;

        internal static void SeatNativeReplicas()
        {
            if (PendingNative.Count == 0 || !Ready || TileRuntime.IsAuthority) return;
            foreach (var entry in PendingNative.ToArray())
            {
                var row = entry.Value;
                var building = TogetherPlaceables.FindNativeBuilding(entry.Key);
                if (!building || building.id != row.Resource) continue;
                SeatNative(building, new Vector2(row.X, row.Y), row.Angle);
                PendingNative.Remove(entry.Key);
            }
        }

        private static void RestoreNative(PlacedStructure room, NativeBuildingRow[] rows)
        {
            if (rows == null || rows.Length > WorldStructureBuilder.MaxSockets) return;
            var restored = new List<(string, BuildingEntity)>();
            foreach (var row in rows)
                if (row != null && !string.IsNullOrWhiteSpace(row.Resource) && row.Health >= .5f && PlaceableRuntime.IsFinite(row.Health) &&
                    StructurePose.ValidRotation(row.Angle) && StructurePose.ValidScale(Mathf.Abs(row.ScaleX)) &&
                    StructurePose.ValidScale(Mathf.Abs(row.ScaleY)) && SpawnNative(row.Resource, new Vector2(row.X, row.Y), row.Angle,
                        row.ScaleX, row.ScaleY, row.Health, out var building))
                    restored.Add((row.Resource, building));
            if (restored.Count != 0) NativeBuildings[room.InstanceId] = restored;
        }

        private static void TrackGroundLoot(PlacedStructure instance, Item item)
        {
            if (item.transform.parent) return;
            if (!GroundLoot.TryGetValue(instance.InstanceId, out var loot))
                GroundLoot.Add(instance.InstanceId, loot = new List<StructureGroundLoot>());
            var tracker = item.gameObject.AddComponent<StructureGroundLoot>();
            tracker.Item = item;
            loot.Add(tracker);
            CclItemSpawnPatch.PreserveGroundLootScale();
        }

        private static GroundLootRow[] CaptureGroundLoot(PlacedStructure instance)
        {
            if (!GroundLoot.TryGetValue(instance.InstanceId, out var loot)) return null;
            loot.RemoveAll(tracker => !tracker || !tracker.Item || tracker.Transferred);
            if (loot.Count == 0)
            {
                GroundLoot.Remove(instance.InstanceId);
                return null;
            }
            var rows = new List<GroundLootRow>();
            foreach (var tracker in loot)
            {
                var item = tracker.Item;
                if (item.transform.parent) continue;
                var position = item.transform.position;
                var scale = item.transform.localScale;
                var row = new GroundLootRow
                {
                    Id = item.id, Condition = item.condition, X = position.x, Y = position.y,
                    Angle = item.transform.eulerAngles.z, ScaleX = scale.x, ScaleY = scale.y
                };
                if (row.Valid(_world)) rows.Add(row);
            }
            return rows.Count == 0 ? null : rows.ToArray();
        }

        private static void RestoreGroundLoot(PlacedStructure instance, GroundLootRow[] loot)
        {
            if (loot == null || loot.Length > WorldStructureBuilder.MaxSockets * 16 * 16) return;
            foreach (var row in loot)
            {
                if (row == null || !row.Valid(_world) || (Item.GlobalItems?.ContainsKey(row.Id) != true &&
                    Resources.Load<GameObject>(row.Id)?.GetComponent<Item>() == null)) continue;
                try
                {
                    var spawned = GameUtil.SpawnItem(row.Id, new Vector2(row.X, row.Y), row.Angle);
                    if (!spawned || !spawned.TryGetComponent<Item>(out var item)) continue;
                    var scale = spawned.transform.localScale;
                    spawned.transform.localScale = new Vector3(row.ScaleX, row.ScaleY, scale.z);
                    item.SetCondition(row.Condition);
                    TrackGroundLoot(instance, item);
                }
                catch (Exception ex) { ScavLibPlugin.Log.LogError($"[ScavLib] Could not restore structure item '{row.Id}': {ex}"); }
            }
        }

        private static bool InBounds(Vector2Int origin, int width, int height) => origin.x >= 1 && origin.y >= 1 &&
            (long)origin.x + width < _world.width && (long)origin.y + height < _world.height;

        private static RectInt GetBounds(WorldStructureDefinition definition, Vector2Int origin, StructureRotation rotation)
        {
            bool swap = rotation == StructureRotation.Clockwise90 || rotation == StructureRotation.CounterClockwise90;
            return new RectInt(origin.x, origin.y, swap ? definition.Height : definition.Width, swap ? definition.Width : definition.Height);
        }

        private static Vector2Int Transform(Vector2Int point, int width, int height, StructureRotation rotation, bool mirror)
        {
            int x = mirror ? width - 1 - point.x : point.x;
            switch (rotation)
            {
                case StructureRotation.Clockwise90: return new Vector2Int(point.y, width - 1 - x);
                case StructureRotation.HalfTurn: return new Vector2Int(width - 1 - x, height - 1 - point.y);
                case StructureRotation.CounterClockwise90: return new Vector2Int(height - 1 - point.y, x);
                default: return new Vector2Int(x, point.y);
            }
        }

        private static PlaceableSurface TransformFace(PlaceableSurface face, StructureRotation rotation, bool mirror)
        {
            var normal = Transform(PlaceableRuntime.Normal(face), 1, 1, rotation, mirror);
            if (normal == Vector2Int.up) return PlaceableSurface.Floor;
            if (normal == Vector2Int.down) return PlaceableSurface.Ceiling;
            return normal == Vector2Int.left ? PlaceableSurface.LeftWall : PlaceableSurface.RightWall;
        }

        internal static void UpdateWorld(WorldGeneration world)
        {
            if (world == null || world != WorldGeneration.world) return;
            if (!TileRuntime.Ready)
            {
                if (_world != null) Clear();
                return;
            }
            if (_world == world && _depth == world.biomeDepth) return;
            Clear();
            _world = world;
            _depth = world.biomeDepth;
            WorldLiquidRuntime.PrepareWorld(world);
            PlaceableRuntime.UpdateWorld(world);
            if (!TileRuntime.IsAuthority) return;
            if (_saveWorld == world && _save != null && _save.Depth == _depth) Restore(_save.Rows, restoreGroundLoot: true);
            else Generate();
            _saveWorld = null;
            _save = null;
        }

        private static void Generate()
        {
            foreach (var definition in GetDefinitions())
            {
                var rule = definition.Generation;
                int count = rule?.GetCount(_depth) ?? 0;
                if (count == 0) continue;
                int seed = _depth;
                foreach (char ch in definition.Id) seed = unchecked(seed * 31 + ch);
                var random = new System.Random(seed);
                for (int index = 0; index < count; index++)
                {
                    for (int attempt = 0; attempt < 128; attempt++)
                    {
                        var rotation = rule.RandomOrientation ? (StructureRotation)random.Next(4) : StructureRotation.None;
                        bool mirror = rule.RandomOrientation && random.Next(2) == 0;
                        if (rule.RandomVerticalFlip && random.Next(2) == 0)
                        {
                            // Vertical reflection is a horizontal reflection followed by a half turn.
                            mirror = !mirror;
                            rotation = (StructureRotation)(((int)rotation + 2) % 4);
                        }
                        var size = GetBounds(definition, Vector2Int.zero, rotation).size;
                        if (_world.width <= size.x + 2 || _world.height <= size.y + 2) break;
                        int x = random.Next(4, Math.Max(5, (int)_world.width - size.x - 4));
                        int y = random.Next(1, (int)_world.height - size.y);
                        if (rule.Placement == StructurePlacement.EmptyFootprint && attempt % 2 == 0)
                        {
                            // Try the exposed surface as well as caves in the interior.
                            y = (int)_world.height - size.y - 2;
                            while (y > 1 && _world.GetBlock(new Vector2Int(x, y - 1)) == 0) y--;
                        }
                        var origin = new Vector2Int(x, y);
                        if (PlayerCamera.main?.body != null &&
                            Vector2.Distance(_world.BlockToWorldPos(origin), PlayerCamera.main.body.transform.position) <= size.magnitude + 5f)
                            continue;
                        if (TryPlace(definition, origin, rotation, mirror, rule.Placement, random.Next(), out _, out _)) break;
                    }
                }
            }
        }

        private static void Add(PlacedStructure instance)
        {
            Instances.Add(instance.InstanceId, instance);
            Order.Add(instance);
        }

        internal static void Clear()
        {
            Instances.Clear();
            Order.Clear();
            GroundLoot.Clear();
            foreach (var prefab in SpawnedPrefabs)
                if (prefab) UnityEngine.Object.Destroy(prefab);
            SpawnedPrefabs.Clear();
            foreach (var row in NativeBuildings.Values.SelectMany(rows => rows))
                if (row.Building) UnityEngine.Object.Destroy(row.Building.gameObject);
            NativeBuildings.Clear();
            PendingNative.Clear();
            _world = null;
        }

        internal static JObject CaptureForSave(int depth, bool checkpoint = false) =>
            Ready && TileRuntime.IsAuthority && depth == _depth &&
            (checkpoint || TogetherWorldSave.WritesWorldFile) && (Order.Count != 0 || Definitions.Count != 0)
                ? Pack(Order, Order.Count, includeGroundLoot: true) : null;

        internal static void StageSave(WorldGeneration world, JToken data)
        {
            _saveWorld = world;
            _save = Decode(data);
        }

        internal static JObject CapturePage(int after)
        {
            if (!Ready || !TileRuntime.IsAuthority || after < 0 || after >= Order.Count) return new JObject();
            int count = Math.Min(PageSize, Order.Count - after);
            return Pack(Order.GetRange(after, count), after + count);
        }

        internal static int ApplyPage(JToken data, int previous)
        {
            if (!Ready || TileRuntime.IsAuthority) return previous;
            var snapshot = Decode(data);
            if (snapshot == null || snapshot.Depth != _depth || snapshot.Rows.Length == 0 ||
                snapshot.Rows.Length > PageSize || snapshot.Cursor != previous + snapshot.Rows.Length) return previous;
            Restore(snapshot.Rows);
            return snapshot.Cursor;
        }

        private static void Restore(IEnumerable<StructureRow> rows, bool restoreGroundLoot = false)
        {
            foreach (var row in rows)
            {
                if (row == null || !Guid.TryParseExact(row.Id, "N", out _) || Instances.ContainsKey(row.Id) ||
                    !WorldStructureBuilder.ValidWorldId(row.Definition) || !Enum.IsDefined(typeof(StructureRotation), row.Rotation) ||
                    row.Width < 1 || row.Height < 1 || row.Width > WorldStructureBuilder.MaxSide || row.Height > WorldStructureBuilder.MaxSide ||
                    !InBounds(new Vector2Int(row.X, row.Y), row.Width, row.Height) || row.Mounts == null ||
                    row.Mounts.Length > WorldStructureBuilder.MaxSockets || row.Mounts.Any(id => !Guid.TryParseExact(id, "N", out _)))
                    continue;
                var bounds = new RectInt(row.X, row.Y, row.Width, row.Height);
                if (Order.Any(value => value.Bounds.Overlaps(bounds))) continue;
                var instance = new PlacedStructure(row.Id, row.Definition, bounds, row.Rotation, row.Mirrored, row.Mounts);
                Add(instance);
                RestorePrefabs(instance);
                if (restoreGroundLoot)
                {
                    RestoreGroundLoot(instance, row.GroundLoot);
                    RestoreNative(instance, row.NativeBuildings);
                }
                else if (row.NativeBuildings != null && row.NativeBuildings.Length <= WorldStructureBuilder.MaxSockets)
                    foreach (var native in row.NativeBuildings)
                        if (native?.NetId is ushort netId && WorldBuildings.Inside(_world, new Vector2(native.X, native.Y)) &&
                            StructurePose.ValidRotation(native.Angle)) PendingNative[netId] = native;
            }
        }

        private static JObject Pack(IEnumerable<PlacedStructure> instances, int cursor, bool includeGroundLoot = false) =>
            JObject.FromObject(new StructureSnapshot
        {
            Version = 1, Depth = _depth, Cursor = cursor, Rows = instances.Select(instance => new StructureRow
            {
                Id = instance.InstanceId, Definition = instance.DefinitionId, X = instance.Bounds.x, Y = instance.Bounds.y,
                Width = instance.Bounds.width, Height = instance.Bounds.height, Rotation = instance.Rotation,
                Mirrored = instance.Mirrored, Mounts = instance.MountIds.ToArray(),
                GroundLoot = includeGroundLoot ? CaptureGroundLoot(instance) : null,
                NativeBuildings = CaptureNative(instance, network: !includeGroundLoot)
            }).ToArray()
        });

        private static StructureSnapshot Decode(JToken data)
        {
            if (!(data is JObject value) || value["Version"] == null) return null;
            try
            {
                var snapshot = value.ToObject<StructureSnapshot>();
                return snapshot.Version == 1 && snapshot.Rows != null ? snapshot : null;
            }
            catch (JsonException ex)
            {
                ScavLibPlugin.Log.LogWarning($"[ScavLib] Invalid structure state: {ex.Message}");
                return null;
            }
        }

        private sealed class PlacementPlan
        {
            internal readonly RectInt Bounds;
            internal readonly Dictionary<Vector2Int, ushort> Terrain = new Dictionary<Vector2Int, ushort>();
            internal readonly Dictionary<Vector2Int, ushort> Backgrounds = new Dictionary<Vector2Int, ushort>();
            internal readonly List<(Vector2Int Cell, byte Index, WorldLiquidDefinition Pool, float Amount)> Liquids =
                new List<(Vector2Int, byte, WorldLiquidDefinition, float)>();
            internal readonly List<(Vector2Int Cell, PlaceableSurface Face, PlaceableObjectDefinition Definition, MountPlacement Pose, float? Health)> Mounts =
                new List<(Vector2Int, PlaceableSurface, PlaceableObjectDefinition, MountPlacement, float?)>();
            internal readonly List<(Vector2Int Cell, string Resource, MountPlacement Pose, float? Health)> Native =
                new List<(Vector2Int, string, MountPlacement, float?)>();
            internal readonly List<(Vector2Int Cell, GameObject Prefab, MountPlacement Pose)> Prefabs =
                new List<(Vector2Int, GameObject, MountPlacement)>();
            internal readonly List<(Vector2Int Cell, StructureLoot Loot)> Loot = new List<(Vector2Int, StructureLoot)>();
            internal PlacementPlan(RectInt bounds) { Bounds = bounds; }
        }

        private sealed class StructureSnapshot
        {
            public int Version;
            public int Depth;
            public int Cursor;
            public StructureRow[] Rows;
        }

        private sealed class StructureRow
        {
            public string Id;
            public string Definition;
            public int X;
            public int Y;
            public int Width;
            public int Height;
            public StructureRotation Rotation;
            public bool Mirrored;
            public string[] Mounts;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public GroundLootRow[] GroundLoot;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public NativeBuildingRow[] NativeBuildings;
        }

        private sealed class NativeBuildingRow
        {
            public string Resource;
            public float X, Y, Angle, ScaleX, ScaleY, Health;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public ushort? NetId;
        }

        private sealed class GroundLootRow
        {
            public string Id;
            public float Condition, X, Y, Angle, ScaleX, ScaleY;

            internal bool Valid(WorldGeneration world) => ContentRegistrationResult.IsValidId(Id) &&
                Condition >= 0f && Condition <= 1f && Angle >= 0f && Angle <= 360f &&
                Mathf.Abs(X) < world.halfWidth - 1f && Mathf.Abs(Y) < world.halfHeight - 1f &&
                ValidScale(ScaleX) && ValidScale(ScaleY);

            private static bool ValidScale(float value) => Mathf.Abs(value) > 0f && Mathf.Abs(value) <= 1000f;
        }
    }

    internal sealed class StructureGroundLoot : MonoBehaviour
    {
        internal Item Item { get; set; }
        internal bool Transferred { get; private set; }

        private void OnTransformParentChanged()
        {
            var parent = transform.parent;
            if (parent && (parent.GetComponent<InventorySlot>() || parent.GetComponent<Limb>() || parent.GetComponent<Container>()))
                Transferred = true;
        }
    }
}
