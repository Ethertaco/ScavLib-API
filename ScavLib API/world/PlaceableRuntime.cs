using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScavLib.assets;
using ScavLib.compat.casmp;
using ScavLib.content;
using UnityEngine;

namespace ScavLib.world
{
    internal static class PlaceableRuntime
    {
        private const int PlacementDepth = 8;
        private const int RestoreRadius = 10;
        internal static readonly IReadOnlyList<PlaceableSurface> Faces = new[]
        {
            PlaceableSurface.Floor, PlaceableSurface.LeftWall, PlaceableSurface.RightWall, PlaceableSurface.Ceiling
        };
        private static readonly Dictionary<string, PlaceableObjectDefinition> Definitions =
            new Dictionary<string, PlaceableObjectDefinition>(StringComparer.Ordinal);
        private static readonly Dictionary<string, PlacedWorldObject> Instances =
            new Dictionary<string, PlacedWorldObject>(StringComparer.Ordinal);
        private static readonly HashSet<(Vector2Int Anchor, PlaceableSurface Face)> Seats =
            new HashSet<(Vector2Int Anchor, PlaceableSurface Face)>();
        private static readonly HashSet<string> Generated = new HashSet<string>(StringComparer.Ordinal);
        private static int _generationDefinitionCount = -1;
        private static WorldGeneration _world;
        private static WorldGeneration _restoreWorld;
        private static Snapshot _restore;

        internal static bool IsAuthority => !TogetherSession.IsRemoteClient;
        internal static bool IsReady => _world != null && _world == WorldGeneration.world && _world.worldExists && !_world.generatingWorld;
        internal static bool HasDefinitions => Definitions.Count > 0;
        internal static int Depth { get; private set; }
        internal static long Revision { get; private set; }

        internal static bool Register(PlaceableObjectDefinition definition)
        {
            if (Definitions.ContainsKey(definition.Id)) return false;
            Definitions.Add(definition.Id, definition);
            WorldBuildings.PublishRegistration(definition.Id, definition);
            return true;
        }

        internal static bool ContainsDefinition(string qualifiedId) => Definitions.ContainsKey(qualifiedId);

        internal static void CheckReload(PlaceableObjectDefinition next)
        {
            if (!next.CanReload)
                throw new InvalidOperationException($"placeable.{next.Id}.definition: Use a basic building for DLL reload.");
            if (!Definitions.TryGetValue(next.Id, out var previous)) return;
            if (!previous.CanReload)
                throw new InvalidOperationException($"placeable.{next.Id}.definition: The existing building uses unsupported components.");
            foreach (var instance in Instances.Values.Where(value => value.Definition == previous))
            {
                if (!AllowsFace(next, instance.Surface))
                    throw new InvalidOperationException($"placeable.{next.Id}.surfaces: A live instance uses a removed mounting face.");
                if (!KeepsBasicComponents(previous, next))
                    throw new InvalidOperationException($"placeable.{next.Id}.components: Keep the live collider, durability and interaction layout.");
            }
        }

        private static bool KeepsBasicComponents(PlaceableObjectDefinition previous, PlaceableObjectDefinition next) =>
            previous.MaxHealth.HasValue == next.MaxHealth.HasValue &&
            (previous.Collision != null || previous.MaxHealth.HasValue) == (next.Collision != null || next.MaxHealth.HasValue) &&
            (previous.OnToggled != null) == (next.OnToggled != null) && (previous.Interaction != null) == (next.Interaction != null);

        internal static void PublishReload(PlaceableObjectDefinition next, ContentReloadTransaction transaction)
        {
            CheckReload(next);
            if (!Definitions.TryGetValue(next.Id, out var current))
            {
                Definitions.Add(next.Id, next);
                transaction.Add(() => Definitions.Remove(next.Id));
                return;
            }

            var previous = current.CopyForReload();
            bool keepsComponents = KeepsBasicComponents(previous, next);
            var instances = Instances.Values.Where(value => value.Definition == current)
                .Select(instance => (instance, instance.Health)).ToArray();
            transaction.Add(() =>
            {
                current.ApplyBasicDefinition(previous);
                WorldBuildings.RefreshTemplate(current, keepsComponents);
                foreach (var state in instances) state.instance.RefreshBasicDefinition(state.Health);
            });
            current.ApplyBasicDefinition(next);
            WorldBuildings.RefreshTemplate(current, keepsComponents);
            foreach (var state in instances) state.instance.RefreshBasicDefinition(state.Health);
        }

        internal static void RemoveRoomDefinition(PlaceableObjectDefinition definition)
        {
            if (!Definitions.TryGetValue(definition.Id, out var current) || !ReferenceEquals(current, definition)) return;
            Definitions.Remove(definition.Id);
            WorldBuildings.ForgetTemplate(definition);
            foreach (var instance in Instances.Values.Where(instance => ReferenceEquals(instance.Definition, definition)).ToArray())
            {
                Forget(instance);
                UnityEngine.Object.Destroy(instance.gameObject);
            }
        }

        internal static void RetireReloadDefinition(string id, ContentReloadTransaction transaction)
        {
            if (!Definitions.TryGetValue(id, out var definition)) return;
            if (Instances.Values.Any(instance => ReferenceEquals(instance.Definition, definition)))
                throw new InvalidOperationException($"placeable.{id}: A placed instance still uses the definition.");
            transaction.Add(() => Definitions.Add(id, definition));
            Definitions.Remove(id);
            WorldBuildings.ForgetTemplate(definition);
        }

        internal static bool TryGetDefinition(string id, out PlaceableObjectDefinition definition) =>
            Definitions.TryGetValue(id, out definition);

        internal static bool Intersects(RectInt bounds) =>
            Seats.Any(seat => bounds.Contains(seat.Anchor) || bounds.Contains(seat.Anchor + Normal(seat.Face)));

        internal static PlacedWorldObject MountExact(PlaceableObjectDefinition definition, Vector2Int anchor,
            PlaceableSurface face, MountPlacement placement, float? health)
        {
            if (!IsReady || !IsAuthority || !AllowsFace(definition, face))
                throw new InvalidOperationException($"The support for '{definition.Id}' at {anchor} is unavailable.");
            bool available = placement?.FreeStanding == true
                ? InBounds(anchor) && !Seats.Contains((anchor, face))
                : IsVacantSupport(anchor, face);
            if (!available)
                throw new InvalidOperationException($"The support for '{definition.Id}' at {anchor} is unavailable.");
            if (!AllowsPlacement(definition, anchor, face, BuildingPlacementSource.Structure))
                throw new InvalidOperationException($"The placement rule for '{definition.Id}' rejected {anchor}.");
            return Mount(definition, anchor, face, placement, health);
        }

        private static PlacedWorldObject Mount(PlaceableObjectDefinition definition, Vector2Int anchor, PlaceableSurface face,
            MountPlacement placement = null, float? health = null, PlacedWorldObject clone = null)
        {
            var instance = Create(definition, anchor, new Entry
            { Id = Guid.NewGuid().ToString("N"), Face = face, Placement = placement, Health = health }, clone);
            Changed();
            return instance;
        }

        private static bool AllowsPlacement(PlaceableObjectDefinition definition, Vector2Int anchor, PlaceableSurface face,
            BuildingPlacementSource source) =>
            definition.Building?.Placement?.Invoke(new BuildingPlacementContext(_world, anchor, face, source)) != false;

        internal static bool TryMountGenerated(PlaceableObjectDefinition definition, Vector2Int anchor, PlaceableSurface face, bool flip = false)
        {
            if (!IsVacantSupport(anchor, face) || !AllowsPlacement(definition, anchor, face, BuildingPlacementSource.WorldGeneration))
                return false;
            Mount(definition, anchor, face, flip ? new MountPlacement { ScaleX = 1f, ScaleY = -1f } : null);
            return true;
        }

        internal static bool TryDropPod(PlaceableObjectDefinition definition, Vector2Int impact,
            IReadOnlyDictionary<Vector2Int, ushort> crater, MountPlacement pose)
        {
            var face = PlaceableSurface.Floor;
            if (!AllowsPlacement(definition, impact + Vector2Int.down, face, BuildingPlacementSource.WorldGeneration)) return false;
            TileRuntime.StampStructure(crater, new Dictionary<Vector2Int, ushort>(), () => Mount(definition, impact, face, pose));
            return true;
        }

        internal static void GenerateBuildings(WorldGeneration world)
        {
            if (!IsReady || !IsAuthority || _world != world || _generationDefinitionCount == Definitions.Count) return;
            _generationDefinitionCount = Definitions.Count;
            foreach (var definition in Definitions.Values.OrderBy(value => value.Id, StringComparer.Ordinal).ToArray())
            {
                var rule = definition.Building?.Generation;
                if (rule == null || (rule.Depths.Length != 0 && !rule.Depths.Contains(Depth)) || !Generated.Add(definition.Id))
                    continue;
                try { BuildingGenerationRuntime.Generate(world, definition, rule); }
                catch (Exception ex) { ScavLibPlugin.Log.LogError($"[ScavLib] Building generation for '{definition.Id}' failed: {ex}"); }
            }
        }

        internal static bool TryPlace(PlaceableObjectDefinition definition, Vector2 origin, PlaceableSurface face,
            out PlacedWorldObject instance, out string error)
        {
            instance = null;
            if (!IsAuthority) { error = "The Together host places world objects."; return false; }
            // A layer-loaded subscriber can place an object before our world update runs that frame.
            if (!IsReady && WorldGeneration.world != null) UpdateWorld(WorldGeneration.world);
            if (!IsReady) { error = "Wait until the layer has finished loading."; return false; }
            if (!AllowsFace(definition, face)) { error = "Choose one mounting face allowed by this definition."; return false; }
            if (!IsFinite(origin.x) || !IsFinite(origin.y) || Mathf.Abs(origin.x) >= _world.halfWidth ||
                Mathf.Abs(origin.y) >= _world.halfHeight) { error = "The placement point is outside the map."; return false; }

            var cell = _world.WorldToBlockPos(origin);
            for (int distance = 0; distance <= PlacementDepth; distance++)
            {
                var candidate = cell - Normal(face) * distance;
                if (!InBounds(candidate)) break;
                if (!TileRuntime.IsSolid(_world.GetBlock(candidate))) continue;
                if (!HasSupport(candidate, face)) break;
                return TryMountDirect(definition, candidate, face, null, out instance, out error);
            }
            error = face == PlaceableSurface.Floor ? "There is no floor close below the placement point." :
                $"There is no exposed {face} close to the placement point.";
            return false;
        }

        internal static bool TryPlaceAlongRay(PlaceableObjectDefinition definition, Vector2 origin, Vector2 direction,
            float range, out PlacedWorldObject instance, out string error)
        {
            instance = null;
            if (!IsAuthority) { error = "The Together host places world objects."; return false; }
            if (!IsReady && WorldGeneration.world) UpdateWorld(WorldGeneration.world);
            if (!IsReady) { error = "Wait until the layer has finished loading."; return false; }
            if (!WorldBuildings.Inside(_world, origin) || !IsFinite(direction.x) || !IsFinite(direction.y) ||
                !IsFinite(range) || range <= 0f || direction.normalized == Vector2.zero)
            { error = "Choose an origin inside the map, a nonzero direction and a positive range."; return false; }

            var hit = Physics2D.RaycastAll(origin, direction.normalized, range, LayerMask.GetMask("Ground"))
                .FirstOrDefault(candidate => candidate.collider.CompareTag("BlockGround"));
            if (!hit || hit.distance <= 0f)
            { error = "The ray did not hit an exposed terrain surface."; return false; }

            var normal = hit.normal;
            PlaceableSurface face = Mathf.Abs(normal.x) > Mathf.Abs(normal.y)
                ? (normal.x > 0f ? PlaceableSurface.RightWall : PlaceableSurface.LeftWall)
                : (normal.y > 0f ? PlaceableSurface.Floor : PlaceableSurface.Ceiling);
            var anchor = _world.WorldToBlockPos(hit.point - normal * 0.05f);
            if (!AllowsFace(definition, face) || !HasSupport(anchor, face))
            { error = $"The hit has no available terrain support for {face}."; return false; }

            var offset = hit.point - SurfacePoint(anchor, face);
            var pose = new MountPlacement { X = offset.x, Y = offset.y, ScaleX = 1f, ScaleY = 1f };
            if (!pose.IsValid)
            { error = "The hit is outside the supporting terrain cell."; return false; }
            return TryMountDirect(definition, anchor, face, pose, out instance, out error);
        }

        private static bool TryMountDirect(PlaceableObjectDefinition definition, Vector2Int anchor, PlaceableSurface face,
            MountPlacement pose, out PlacedWorldObject instance, out string error)
        {
            instance = null;
            if (Seats.Contains((anchor, face))) { error = "A placeable object already occupies this support face."; return false; }
            try
            {
                if (!AllowsPlacement(definition, anchor, face, BuildingPlacementSource.Direct))
                { error = $"The placement rule for '{definition.Id}' rejected {anchor}."; return false; }
                instance = Mount(definition, anchor, face, pose);
            }
            catch (Exception ex)
            {
                error = $"Could not place '{definition.Id}': {ex.GetBaseException().Message}";
                ScavLibPlugin.Log.LogError($"[ScavLib] {error}");
                return false;
            }
            error = null;
            return true;
        }

        internal static bool TrySpawnAt(PlaceableObjectDefinition definition, Vector2 point, float angle, PlaceableSurface face,
            out PlacedWorldObject instance, out string error) =>
            TrySpawn(definition, point, angle, Vector2.one, face, null, out instance, out error);

        internal static bool TryAttachPrefab(PlaceableObjectDefinition definition, PlacedWorldObject clone, out string error)
        {
            var pose = clone.transform;
            var face = Faces.First(candidate => AllowsFace(definition, candidate));
            return TrySpawn(definition, pose.position, pose.eulerAngles.z, pose.localScale, face, clone, out _, out error);
        }

        private static bool TrySpawn(PlaceableObjectDefinition definition, Vector2 point, float angle, Vector2 scale,
            PlaceableSurface face, PlacedWorldObject clone, out PlacedWorldObject instance, out string error)
        {
            instance = null;
            if (!IsAuthority) { error = "The Together host spawns buildings."; return false; }
            if (!IsReady && WorldGeneration.world) UpdateWorld(WorldGeneration.world);
            if (!IsReady || !WorldBuildings.Inside(_world, point) || !IsFinite(angle) || !AllowsFace(definition, face) ||
                !StructurePose.ValidScale(Mathf.Abs(scale.x)) || !StructurePose.ValidScale(Mathf.Abs(scale.y)))
            { error = "Choose a valid pose and face within the loaded layer."; return false; }

            var anchor = _world.WorldToBlockPos(point);
            try
            {
                if (Seats.Contains((anchor, face)) || !AllowsPlacement(definition, anchor, face, BuildingPlacementSource.Direct))
                { error = "The location is occupied or rejected by the placement rule."; return false; }
                var offset = point - _world.BlockToWorldPos(anchor);
                instance = Mount(definition, anchor, face, new MountPlacement
                {
                    X = offset.x, Y = offset.y, Angle = Mathf.DeltaAngle(0f, angle),
                    ScaleX = scale.x, ScaleY = scale.y, FreeStanding = true
                }, clone: clone);
            }
            catch (Exception ex)
            {
                error = ex.GetBaseException().Message;
                return false;
            }
            error = null;
            return true;
        }

        internal static bool TryGet(PlaceableObjectDefinition definition, string id, out PlacedWorldObject instance)
        {
            if (IsReady && id != null && Instances.TryGetValue(id, out instance) && instance != null && instance.Definition == definition)
                return true;
            instance = null;
            return false;
        }

        internal static PlacedWorldObject FindUsable(Body player, Vector2 point)
        {
            if (!IsReady) return null;
            PlacedWorldObject closest = null;
            float distance = float.PositiveInfinity;
            foreach (var instance in Instances.Values)
            {
                if (instance == null || !instance.CanUse(player) || !instance.Covers(point)) continue;
                float candidate = (point - (Vector2)instance.transform.position).sqrMagnitude;
                if (candidate >= distance) continue;
                closest = instance;
                distance = candidate;
            }
            return closest;
        }

        internal static bool TryUse(PlacedWorldObject instance, Body player)
        {
            if (!IsReady || instance == null || !instance.CanUse(player)) return false;
            return IsAuthority ? TryUseOnAuthority(instance.InstanceId, instance.InteractionCount, player) :
                TogetherPlaceables.SendInteraction(instance.InstanceId, instance.InteractionCount);
        }

        internal static bool TryUseOnAuthority(string id, int expectedCount, Body player) => IsReady && IsAuthority &&
            Instances.TryGetValue(id, out var instance) && instance != null && instance.ApplyUse(player, expectedCount);

        internal static bool Remove(PlacedWorldObject instance)
        {
            if (!IsAuthority || !Forget(instance)) return false;
            instance.Retire();
            return true;
        }

        internal static bool Forget(PlacedWorldObject instance)
        {
            if (instance.InstanceId == null || !Instances.TryGetValue(instance.InstanceId, out var present) || present != instance)
                return false;
            Instances.Remove(instance.InstanceId);
            Seats.Remove((instance.Anchor, instance.Surface));
            if (IsAuthority) Changed();
            return true;
        }

        internal static void Changed() => Revision++;

        private static bool InBounds(Vector2Int cell) => cell.x >= 0 && cell.x < _world.width &&
            cell.y >= 0 && cell.y < _world.height;

        internal static bool HasSupport(Vector2Int cell, PlaceableSurface face)
        {
            var outside = cell + Normal(face);
            return InBounds(cell) && InBounds(outside) && TileRuntime.IsSolid(_world.GetBlock(cell)) &&
                !TileRuntime.IsSolid(_world.GetBlock(outside));
        }

        private static bool IsVacantSupport(Vector2Int cell, PlaceableSurface face) =>
            !Seats.Contains((cell, face)) && HasSupport(cell, face);

        internal static Vector2 SurfacePoint(Vector2Int cell, PlaceableSurface face) =>
            _world.BlockToWorldPos(cell) + (Vector2)Normal(face) * 0.5f;

        internal static Vector2Int Normal(PlaceableSurface face)
        {
            switch (face)
            {
                case PlaceableSurface.Floor: return Vector2Int.up;
                case PlaceableSurface.LeftWall: return Vector2Int.left;
                case PlaceableSurface.RightWall: return Vector2Int.right;
                case PlaceableSurface.Ceiling: return Vector2Int.down;
                default: return Vector2Int.zero;
            }
        }

        private static bool AllowsFace(PlaceableObjectDefinition definition, PlaceableSurface face) =>
            Normal(face) != Vector2Int.zero && (definition.Surfaces & face) == face;

        internal static bool IsFinite(float value) => !float.IsInfinity(value) && !float.IsNaN(value);

        private static PlacedWorldObject Create(PlaceableObjectDefinition definition, Vector2Int anchor, Entry row, PlacedWorldObject clone = null)
        {
            var instance = clone ?? UnityEngine.Object.Instantiate(WorldBuildings.Template(definition)).GetComponent<PlacedWorldObject>();
            var go = instance.gameObject;
            go.name = definition.Name;
            go.transform.SetParent(_world.transform, false);
            Vector2 normal = Normal(row.Face);
            var position = SurfacePoint(anchor, row.Face) - normal * definition.Sprite.bounds.min.y;
            float angle = Vector2.SignedAngle(Vector2.up, normal);
            if (row.Placement != null)
            {
                if (row.Placement.FreeStanding)
                {
                    position = _world.BlockToWorldPos(anchor);
                    angle = 0f;
                }
                position += new Vector2(row.Placement.X, row.Placement.Y);
                angle += row.Placement.Angle;
                go.transform.localScale = new Vector3(row.Placement.ScaleX, row.Placement.ScaleY, 1f);
            }
            go.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, 0f, angle));
            try
            {
                instance.Initialize(definition, row.Id, anchor, row.Face, row.Count, row.Left, row.Toggles, row.Health, row.Phase);
                instance.InitialPlacement = row.Placement;
                instance.InitializeImpact(row.ImpactSpent);
                instance.RestorePose(row.Pose);
                Instances.Add(row.Id, instance);
                Seats.Add((anchor, row.Face));
                foreach (var type in definition.Components) go.AddComponent(type);
                go.SetActive(true);
                return instance;
            }
            catch
            {
                Forget(instance);
                instance.Retire();
                throw;
            }
        }

        internal static void UpdateWorld(WorldGeneration world)
        {
            if (world != WorldGeneration.world) return;
            if (!world.worldExists || world.generatingWorld)
            {
                if (_world != null) ClearWorld();
                return;
            }
            if (_world == world && Depth == world.biomeDepth) return;
            ClearWorld();
            _world = world;
            Depth = world.biomeDepth;
            if (_restoreWorld != world || _restore == null || _restore.Depth != Depth) return;

            var snapshot = _restore;
            _restore = null;
            _restoreWorld = null;
            if (snapshot.Generated != null) Generated.UnionWith(snapshot.Generated);
            foreach (var row in snapshot.Objects)
            {
                if (!TryResolve(row, out var definition) || Instances.ContainsKey(row.Id)) continue;
                var saved = new Vector2Int(row.X, row.Y);
                if ((row.Pose != null || row.Placement?.FreeStanding == true) && !Seats.Contains((saved, row.Face)))
                    Create(definition, saved, row);
                else if (row.Pose == null && row.Placement?.FreeStanding != true && FindRestoreSeat(saved, row.Face, out var anchor))
                    Create(definition, anchor, row);
                else
                    ScavLibPlugin.Log.LogWarning($"[ScavLib] No {row.Face} support remained near saved placeable '{row.Definition}' ({row.X}, {row.Y}).");
            }
        }

        private static bool FindRestoreSeat(Vector2Int saved, PlaceableSurface face, out Vector2Int anchor)
        {
            // Checkpoints may regenerate terrain. Prefer the exact tile, then the closest support with the same face.
            for (int radius = 0; radius <= RestoreRadius; radius++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    int dy = radius - Math.Abs(dx);
                    var above = saved + new Vector2Int(dx, dy);
                    if (HasSupport(above, face) && !Seats.Contains((above, face))) { anchor = above; return true; }
                    var below = saved + new Vector2Int(dx, -dy);
                    if (dy != 0 && HasSupport(below, face) && !Seats.Contains((below, face))) { anchor = below; return true; }
                }
            }
            anchor = default;
            return false;
        }

        internal static void ClearWorld()
        {
            var retired = Instances.Values.ToArray();
            Instances.Clear();
            Seats.Clear();
            Generated.Clear();
            _generationDefinitionCount = -1;
            _world = null;
            SpriteAnimationEffects.Clear();
            foreach (var instance in retired)
                if (instance != null) instance.Retire();
            Changed();
            TogetherPlaceables.ResetReplica();
        }

        internal static JObject CaptureForSave(int depth, bool isWorldCheckpoint = false) =>
            IsReady && IsAuthority && Depth == depth && (Instances.Count > 0 || Generated.Count > 0) &&
            (isWorldCheckpoint || TogetherWorldSave.WritesWorldFile) ? Capture() : null;

        internal static void StageSave(WorldGeneration world, JToken data)
        {
            if (world == null || !IsAuthority || !TryDecode(data, out var snapshot)) return;
            _restoreWorld = world;
            _restore = snapshot;
        }

        internal static JObject Capture() => JObject.FromObject(new Snapshot
        {
            Version = 2,
            Depth = Depth,
            Revision = Revision,
            Generated = Generated.Count == 0 ? null : Generated.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
            Objects = Instances.Values.Where(instance => instance != null && instance.TrapPhase != PlaceableTrapPhase.Spent)
            .Select(instance => new Entry
            {
                Id = instance.InstanceId, Definition = instance.Definition.Id, X = instance.Anchor.x, Y = instance.Anchor.y,
                Face = instance.Surface, Health = instance.Health, Phase = instance.TrapPhase,
                Count = instance.ActivationCount, Left = instance.RemainingSeconds, Toggles = instance.InteractionCount,
                Pose = instance.CapturePose(), Placement = instance.InitialPlacement, ImpactSpent = instance.ImpactSpent
            }).ToArray()
        });

        internal static long ApplyReplica(JToken data, long previousRevision)
        {
            if (!IsReady || IsAuthority || !TryDecode(data, out var snapshot) ||
                snapshot.Depth != Depth || snapshot.Revision <= previousRevision) return previousRevision;

            var rows = new Dictionary<string, (Entry State, Vector2Int Anchor, PlaceableObjectDefinition Definition)>(StringComparer.Ordinal);
            var claimed = new HashSet<(Vector2Int, PlaceableSurface)>();
            foreach (var row in snapshot.Objects)
            {
                if (!TryResolve(row, out var definition) || rows.ContainsKey(row.Id)) continue;
                var anchor = new Vector2Int(row.X, row.Y);
                if (claimed.Add((anchor, row.Face))) rows.Add(row.Id, (row, anchor, definition));
            }
            foreach (var instance in Instances.Values.ToArray())
            {
                if (instance != null && rows.TryGetValue(instance.InstanceId, out var row) &&
                    instance.Anchor == row.Anchor && instance.Surface == row.State.Face && instance.Definition == row.Definition)
                    continue;
                if (Forget(instance) && instance != null) instance.Retire();
            }
            foreach (var pair in rows)
            {
                var row = pair.Value;
                if (Instances.TryGetValue(pair.Key, out var instance))
                {
                    instance.RestoreState(row.State.Count, row.State.Left, row.State.Toggles, row.State.Health, row.State.Phase);
                    instance.ImpactSpent = row.State.ImpactSpent;
                    instance.RestorePose(row.State.Pose);
                }
                else
                    Create(row.Definition, row.Anchor, row.State);
            }
            return snapshot.Revision;
        }

        private static bool TryResolve(Entry row, out PlaceableObjectDefinition definition)
        {
            definition = null;
            return row != null && Guid.TryParseExact(row.Id, "N", out _) && !string.IsNullOrEmpty(row.Definition) &&
                InBounds(new Vector2Int(row.X, row.Y)) && row.Count >= 0 && IsFinite(row.Left) && row.Left >= 0f &&
                row.Toggles >= 0 && Definitions.TryGetValue(row.Definition, out definition) && AllowsFace(definition, row.Face) &&
                ValidTrapPhase(row.Phase, definition.Trap) &&
                (row.Placement == null || row.Placement.IsValid) &&
                (row.Pose == null || definition.CanMove && row.Pose.IsValid) &&
                (!row.Health.HasValue || (definition.MaxHealth.HasValue && IsFinite(row.Health.Value) && row.Health.Value > 0f));
        }

        private static bool ValidTrapPhase(PlaceableTrapPhase? phase, PlaceableTrap trap) =>
            !phase.HasValue || trap != null &&
            (phase == PlaceableTrapPhase.Ready || phase == PlaceableTrapPhase.Armed ||
             phase == PlaceableTrapPhase.Recovering && trap.Rearm);

        private static bool TryDecode(JToken data, out Snapshot snapshot)
        {
            snapshot = null;
            if (!(data is JObject)) return false;
            try { snapshot = data.ToObject<Snapshot>(); }
            catch (JsonException ex) { ScavLibPlugin.Log.LogWarning($"[ScavLib] Ignored invalid placeable state: {ex.Message}"); }
            return snapshot != null && (snapshot.Version == 1 || snapshot.Version == 2) && snapshot.Objects != null;
        }

        private sealed class Snapshot
        {
            public int Version;
            public int Depth;
            public long Revision;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public string[] Generated;
            public Entry[] Objects;
        }

        private sealed class Entry
        {
            public string Id;
            public string Definition;
            public int X;
            public int Y;
            public PlaceableSurface Face = PlaceableSurface.Floor;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public float? Health;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public PlaceableTrapPhase? Phase;
            public int Count;
            public float Left;
            // Keep the existing save field name for the interaction counter.
            [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
            public int Toggles;
            [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
            public bool ImpactSpent;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public BuildingPose Pose;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public MountPlacement Placement;
        }
    }

    [HarmonyPatch(typeof(WorldGeneration), "Update")]
    internal static class PlaceableWorldPatch
    {
        private static void Postfix(WorldGeneration __instance)
        {
            if (!PlaceableRuntime.HasDefinitions) return;
            PlaceableRuntime.UpdateWorld(__instance);
            PlaceableRuntime.GenerateBuildings(__instance);
            TogetherPlaceables.Tick();
        }
    }
}
