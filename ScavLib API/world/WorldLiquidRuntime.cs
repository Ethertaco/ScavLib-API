using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using ScavLib.compat.casmp;
using ScavLib.event_bus.patches;
using UnityEngine;
using UnityEngine.Tilemaps;
using Object = UnityEngine.Object;

namespace ScavLib.world
{
    internal static class WorldLiquidRuntime
    {
        internal const int PageSize = 32;
        private const int CellLimit = 8192;
        private const int JournalLimit = CellLimit * 2;
        private static readonly Vector2Int[] Neighbors = { Vector2Int.down, Vector2Int.left, Vector2Int.right, Vector2Int.up };
        private static readonly Dictionary<string, WorldLiquidDefinition> Definitions = new Dictionary<string, WorldLiquidDefinition>();
        private static readonly Dictionary<Vector2Int, (string Id, float Amount)> Cells = new Dictionary<Vector2Int, (string, float)>();
        private static readonly Dictionary<Vector2Int, long> CellRevisions = new Dictionary<Vector2Int, long>();
        private static readonly SortedDictionary<long, Vector2Int> Changes = new SortedDictionary<long, Vector2Int>();
        private static readonly Dictionary<string, Tile> SurfaceTiles = new Dictionary<string, Tile>();
        private static readonly Dictionary<Material, Tilemap> MaterialSurfaces = new Dictionary<Material, Tilemap>();
        private static readonly Dictionary<Vector2Int, Tilemap> Painted = new Dictionary<Vector2Int, Tilemap>();
        private static readonly Dictionary<Body, WorldLiquidState> Contacts = new Dictionary<Body, WorldLiquidState>();
        private static readonly HashSet<Body> SeenBodies = new HashSet<Body>();
        private static readonly ConditionalWeakTable<Body, DrinkTimer> DrinkTimers = new ConditionalWeakTable<Body, DrinkTimer>();
        private static WorldGeneration _world, _saveWorld;
        private static JObject _saved;
        private static int _depth;
        private static long _revision, _epoch;
        private static bool _generatePending;
        private static Tilemap _surface;
        private static GameObject _surfaceRoot;
        private static Sprite _defaultSprite;
        private static float _lastContact, _lastValidation;

        internal static bool Available { get; set; }
        private static bool ActiveWorld => _world && _world == WorldGeneration.world && _world.worldExists && !_world.generatingWorld;
        internal static bool Ready => ActiveWorld && _world.biomeDepth == _depth;
        internal static bool Authority => !TogetherSession.IsRemoteClient;
        internal static int Depth => _depth;
        internal static bool HasDefinitions => Definitions.Count != 0;
        internal static bool ValidAmount(float value) => value > 0f && PlaceableRuntime.IsFinite(value);

        internal static string Register(WorldLiquidDefinition value, out WorldLiquidDefinition registered)
        {
            registered = null;
            if (Definitions.ContainsKey(value.Id)) return $"id: '{value.Id}' is already registered.";
            Definitions.Add(value.Id, value);
            registered = value;
            foreach (var pair in Cells.Where(pair => pair.Value.Id == value.Id))
            {
                NativeFluidRuntime.MirrorPool(pair.Key, value.Id);
                Paint(pair.Key);
            }
            return null;
        }

        internal static bool TryGetDefinition(string id, out WorldLiquidDefinition definition) =>
            Definitions.TryGetValue(id ?? "", out definition);

        internal static IReadOnlyList<WorldLiquidDefinition> GetDefinitions() =>
            Definitions.Values.OrderBy(value => value.Id, StringComparer.Ordinal).ToArray();

        internal static void RemoveRoomDefinition(WorldLiquidDefinition definition)
        {
            if (!Definitions.TryGetValue(definition.Id, out var current) || !ReferenceEquals(current, definition)) return;
            Definitions.Remove(definition.Id);
            NativeFluidRuntime.ForgetPool(definition.Id);
            foreach (var pair in Cells.Where(pair => pair.Value.Id == definition.Id)) Paint(pair.Key);
        }

        internal static bool TryGetAt(Vector2Int cell, out WorldLiquidState state)
        {
            state = default;
            if (!Ready || !Cells.TryGetValue(cell, out var row) || !TryGetDefinition(row.Id, out var definition)) return false;
            state = new WorldLiquidState(definition, cell, Mathf.Min(row.Amount, definition.Capacity));
            return true;
        }

        internal static IReadOnlyList<WorldLiquidState> GetCells(WorldLiquidDefinition definition)
        {
            var result = new List<WorldLiquidState>();
            foreach (var cell in Cells.Keys)
                if (TryGetAt(cell, out var state) && (definition == null || definition == state.Definition)) result.Add(state);
            return result;
        }

        internal static bool ContainsCell(Vector2Int cell) => Ready && Cells.ContainsKey(cell);

        internal static bool AllowsFluidSwap(Vector2Int cell) =>
            !Ready || !Cells.TryGetValue(cell, out var row) || CanFlow(row.Id);

        internal static bool CanFlow(string id) =>
            Ready && Authority && Definitions.TryGetValue(id, out var definition) && definition.Options.Flows;

        internal static void FollowFluidSwap(Vector2Int one, Vector2Int two, byte atOne, byte atTwo)
        {
            bool hadOne = Cells.TryGetValue(one, out var fromOne);
            bool hadTwo = Cells.TryGetValue(two, out var fromTwo);
            if (!hadOne && !hadTwo) return;

            bool movedToOne = hadTwo && NativeFluidRuntime.MatchesPool(atOne, fromTwo.Id);
            bool movedToTwo = hadOne && NativeFluidRuntime.MatchesPool(atTwo, fromOne.Id);
            if (hadOne || movedToOne)
                Set(one, movedToOne ? fromTwo.Id : null, movedToOne ? fromTwo.Amount : 0f);
            if (hadTwo || movedToTwo)
                Set(two, movedToTwo ? fromOne.Id : null, movedToTwo ? fromOne.Amount : 0f);
        }

        internal static (string Id, float Amount) GetStructureCell(Vector2Int cell) =>
            Ready && Cells.TryGetValue(cell, out var row) ? row : default;

        internal static bool HasStructureCapacity(int added) => Cells.Count + added <= CellLimit;

        internal static void SetStructureCell(Vector2Int cell, string id, float amount)
        {
            if (Ready && (id != null || Cells.ContainsKey(cell))) Set(cell, id, amount);
        }

        internal static bool TryPlace(WorldLiquidDefinition definition, Vector2Int cell, float amount, out string error)
        {
            error = null;
            if (!Ready || !Authority) error = "The host must have a loaded layer.";
            else if (!ValidAmount(amount) || amount > definition.Capacity) error = "The volume must be positive and within capacity.";
            else if (Cells.Count >= CellLimit) error = "The layer has reached the world liquid cell limit.";
            else if (!Open(cell) || Cells.ContainsKey(cell)) error = "Choose an empty cell without terrain or another liquid.";
            if (error != null) return false;
            Set(cell, definition.Id, amount);
            return true;
        }

        internal static int FloodFill(WorldLiquidDefinition definition, Vector2Int origin, int limit)
        {
            if (!Ready || !Authority || limit < 1 || limit > 128) return 0;
            var queue = new Queue<Vector2Int>();
            var visited = new HashSet<Vector2Int> { origin };
            queue.Enqueue(origin);
            int placed = 0;
            while (queue.Count != 0 && placed < limit)
            {
                var cell = queue.Dequeue();
                if (!TryPlace(definition, cell, definition.Capacity, out _)) continue;
                placed++;
                foreach (var direction in Neighbors)
                {
                    var next = cell + direction;
                    if (next.y <= origin.y && visited.Add(next)) queue.Enqueue(next);
                }
            }
            return placed;
        }

        internal static bool TryRemove(WorldLiquidDefinition definition, Vector2Int cell)
        {
            if (!Authority || !TryGetAt(cell, out var state) || state.Definition != definition) return false;
            Set(cell, null, 0f);
            return true;
        }

        internal static float Drink(Vector2Int cell, Body body, float amount)
        {
            if (!Authority || !body || !body.alive || !TryGetAt(cell, out var state)) return 0f;
            float used = DrawDrink(state, amount);
            if (used > 0f) ApplyDrink(state.Definition, used, body);
            return used;
        }

        internal static float DrawRemoteDrink(Vector2Int cell, Body body, out string id)
        {
            id = null;
            if (!Authority || !body || !body.alive || !body.conscious || !TryGetAt(cell, out var state) ||
                (body.transform.position - (Vector3)_world.BlockToWorldPos(cell)).sqrMagnitude > 6.25f) return 0f;
            var timer = DrinkTimers.GetValue(body, _ => new DrinkTimer());
            if (timer.Latest > Time.unscaledTime) return 0f;
            float used = DrawDrink(state, state.Definition.Options.DrinkAmount);
            if (used > 0f)
            {
                timer.Latest = Time.unscaledTime + 1.75f;
                id = state.Definition.Id;
            }
            return used;
        }

        private static float DrawDrink(WorldLiquidState state, float amount)
        {
            if (!ValidAmount(amount) || !state.Definition.Options.Drink || DrinkEffect(state.Definition) == null) return 0f;
            float used = Mathf.Min(amount, state.Amount);
            if (state.Definition.Options.ConsumeDrink) Consume(state, used);
            return used;
        }

        private static LiquidType.OnDrink DrinkEffect(WorldLiquidDefinition definition) =>
            definition.Options.OnDrink ?? (Liquids.Registry.TryGetValue(definition.LiquidId, out var liquid) ? liquid.onDrink : null);

        internal static void ApplyDrink(WorldLiquidDefinition definition, float amount, Body body)
        {
            if (!body || !body.alive || !ValidAmount(amount)) return;
            try
            {
                var effect = DrinkEffect(definition);
                if (effect != null) LiquidDrinkEvents.InvokeWorldDrink(effect, amount, body);
            }
            catch (Exception ex) { LogCallback(definition, "drink", ex); }
        }

        internal static float Fill(Vector2Int cell, WaterContainerItem container, float amount)
        {
            if (!Authority || !container || !ValidAmount(amount) || !TryGetAt(cell, out var state)) return 0f;
            var options = state.Definition.Options;
            string id = options.FillLiquidId ?? options.LiquidId;
            if (!options.Fill || !Liquids.Registry.ContainsKey(id)) return 0f;
            float used = container.AddLiquid(id, Mathf.Min(amount, state.Amount));
            if (used > 0 && options.ConsumeFill) Consume(state, used);
            return used;
        }

        private static void Consume(WorldLiquidState state, float amount)
        {
            if (state.Definition.Inexhaustible) return;
            float remaining = state.Amount - amount;
            Set(state.Cell, remaining > .0001f ? state.Definition.Id : null, remaining);
        }

        private static bool InBounds(Vector2Int pos) =>
            pos.x > 0 && pos.y > 0 && pos.x < _world.width - 1 && pos.y < _world.height - 1;

        private static bool Open(Vector2Int cell) =>
            InBounds(cell) && NativeFluidRuntime.ReadUnderlying(FluidManager.main.fluid, cell) == 0 && _world.GetBlock(cell) == 0;

        private static void Set(Vector2Int cell, string id, float amount)
        {
            if (id == null) Cells.Remove(cell);
            else Cells[cell] = (id, amount);
            NativeFluidRuntime.MirrorPool(cell, id);
            if (Authority)
            {
                Track(cell);
                if (Changes.Count > JournalLimit)
                {
                    ResetJournal();
                    foreach (var current in Cells.Keys) Track(current);
                }
            }
            Paint(cell);
        }

        internal static void RemapNativeCells(string id, byte index)
        {
            foreach (var entry in Cells)
                if (entry.Value.Id == id) NativeFluidRuntime.MirrorPool(entry.Key, index);
        }

        private static void Track(Vector2Int cell)
        {
            if (CellRevisions.TryGetValue(cell, out long old)) Changes.Remove(old);
            CellRevisions[cell] = ++_revision;
            Changes.Add(_revision, cell);
        }

        private static void ResetJournal()
        {
            _epoch++;
            _revision = 0;
            CellRevisions.Clear();
            Changes.Clear();
        }

        internal static void PrepareWorld(WorldGeneration world)
        {
            if (!Available || world != WorldGeneration.world) return;
            if (!world.worldExists || world.generatingWorld)
            {
                if (_world) ResetWorld();
                return;
            }
            if (FluidManager.main?.fluid == null || FluidManager.main.fluid.GetLength(0) != world.width ||
                FluidManager.main.fluid.GetLength(1) != world.height) return;
            if (_world != world || _depth != world.biomeDepth)
            {
                ResetWorld();
                _world = world;
                _depth = world.biomeDepth;
                if (Authority)
                {
                    if (_saveWorld == world && _saved != null && Integer(_saved["depth"], out long savedDepth) && savedDepth == _depth)
                        ApplyRows((JArray)_saved["cells"], CellLimit, validateTerrain: true);
                    else
                        _generatePending = true;
                }
                _saveWorld = null;
                _saved = null;
            }
        }

        internal static void UpdateWorld(WorldGeneration world)
        {
            PrepareWorld(world);
            if (!Ready) return;
            if (_generatePending)
            {
                _generatePending = false;
                Generate();
            }

            if (Cells.Count > 0 && Authority && Time.time >= _lastValidation + 1f)
            {
                _lastValidation = Time.time;
                foreach (var cell in Cells.Keys.Where(cell => !Open(cell)).ToArray()) Set(cell, null, 0f);
            }
            if (Time.time >= _lastContact + .1f && (Cells.Count > 0 || Contacts.Count > 0))
            {
                float seconds = Mathf.Min(.25f, Time.time - _lastContact);
                _lastContact = Time.time;
                TickContacts(seconds);
            }
            TogetherWorldLiquids.Tick();
        }

        private static void Generate()
        {
            if (!Definitions.Values.Any(value => value.Options.Layers != null)) return;
            int width = (int)_world.width, height = (int)_world.height;
            if (width < 8 || height < 10) return;
            Vector2Int start = PlayerCamera.main && PlayerCamera.main.body
                ? _world.WorldToBlockPos(PlayerCamera.main.body.transform.position) : new Vector2Int(-100, -100);
            foreach (var definition in Definitions.Values.OrderBy(value => value.Id, StringComparer.Ordinal))
            {
                var rules = definition.Options;
                if (rules.Layers == null || (rules.Layers.Length > 0 && !rules.Layers.Contains(_depth))) continue;
                int seed = _depth;
                foreach (char c in definition.Id) seed = unchecked(seed * 31 + c);
                var random = new System.Random(seed);
                for (int pool = 0; pool < rules.Pools && Cells.Count < CellLimit; pool++)
                for (int attempt = 0; attempt < 256; attempt++)
                {
                    var at = new Vector2Int(random.Next(3, width - 3), random.Next(4, height - 4));
                    if ((start - at).sqrMagnitude < 32 * 32 || !Open(at) ||
                        !TileRuntime.IsSolid(_world.GetBlock(at + Vector2Int.down))) continue;
                    if (FloodFill(definition, at, rules.CellsPerPool) > 0) break;
                }
            }
        }

        private static void TickContacts(float seconds)
        {
            var local = PlayerCamera.main?.body;
            if (local && local.alive && TryContact(local, out var exposure))
                ApplyExposure(local, exposure.Definition, seconds);
            if (!Authority) return;
            SeenBodies.Clear();
            foreach (var body in TogetherSession.LivingBodies().ToArray())
            {
                if (!body || !body.alive) continue;
                bool inside = TryContact(body, out var current);
                if (inside) SeenBodies.Add(body);
                bool wasInside = Contacts.TryGetValue(body, out var prior);
                if (wasInside && (!inside || current.Definition != prior.Definition))
                {
                    Contacts.Remove(body);
                    InvokeContact(prior.Definition.Options.Exit, body, prior, 0f, "exit");
                }
                if (!inside) continue;
                Contacts[body] = current;
                if (!wasInside || prior.Definition != current.Definition)
                    InvokeContact(current.Definition.Options.Enter, body, current, 0f, "enter");
                InvokeContact(current.Definition.Options.Stay, body, current, seconds, "stay");
            }
            foreach (var body in Contacts.Keys.Where(body => !SeenBodies.Contains(body)).ToArray())
            {
                var prior = Contacts[body];
                Contacts.Remove(body);
                if (body) InvokeContact(prior.Definition.Options.Exit, body, prior, 0f, "exit");
            }
        }

        private static bool TryContact(Body body, out WorldLiquidState state)
        {
            Vector2 center = body.transform.position;
            if (TryGetAt(_world.WorldToBlockPos(center), out state)) return true;
            if (!body.col) return false;
            var feet = center + body.col.offset + Vector2.down * Mathf.Max(0f, body.col.size.y * .5f - .15f);
            return TryGetAt(_world.WorldToBlockPos(feet), out state);
        }

        private static void ApplyExposure(Body body, WorldLiquidDefinition definition, float seconds)
        {
            var options = definition.Options;
            if (options.Wet) body.wetness = Mathf.Clamp(body.wetness + options.Wetness * seconds, 0f, 100f);
            body.temperature += options.Temperature * seconds;
            body.sicknessAmount = Mathf.Max(0f, body.sicknessAmount + options.Sickness * seconds);
            body.dirtyness = Mathf.Clamp(body.dirtyness + options.Dirt * seconds, 0f, 100f);
            body.liquidSlipTime = Mathf.Clamp01(body.liquidSlipTime + options.Slip * seconds);
            if (options.BalanceDrain > 0f)
            {
                body.liquidRagdollBar = Mathf.Clamp01(body.liquidRagdollBar - options.BalanceDrain * seconds);
                if (body.liquidRagdollBar <= 0f && body.standing) body.Ragdoll();
            }
            if (options.Disinfect > 0f && body.limbs != null)
                foreach (var limb in body.limbs)
                    if (limb && !limb.dismembered && TryGetAt(_world.WorldToBlockPos(limb.transform.position), out var pool) &&
                        pool.Definition == definition) limb.SetDisinfect(options.Disinfect * seconds);
        }

        private static void InvokeContact(Action<WorldLiquidContact> callback, Body body, WorldLiquidState state, float seconds, string phase)
        {
            try { callback?.Invoke(new WorldLiquidContact(body, state, seconds)); }
            catch (Exception ex) { LogCallback(state.Definition, phase, ex); }
        }

        private static void LogCallback(WorldLiquidDefinition definition, string phase, Exception ex) =>
            ScavLibPlugin.Log.LogWarning($"[ScavLib] World liquid '{definition.Id}' {phase} callback: {ex}");

        private static void ResetWorld()
        {
            if (_surfaceRoot) Object.Destroy(_surfaceRoot);
            _surface = null;
            _surfaceRoot = null;
            MaterialSurfaces.Clear();
            Painted.Clear();
            _world = null;
            _generatePending = false;
            Cells.Clear();
            NativeFluidRuntime.ClearMirrors();
            Contacts.Clear();
            _lastContact = _lastValidation = Time.time;
            ResetJournal();
            TogetherWorldLiquids.Reset();
        }

        internal static void OnWorldDestroyed(WorldGeneration world)
        {
            if (ReferenceEquals(_world, world)) ResetWorld();
            if (!ReferenceEquals(_saveWorld, world)) return;
            _saveWorld = null;
            _saved = null;
        }

        internal static Color ColorOf(WorldLiquidDefinition definition)
        {
            if (definition.Options.Tint is Color tint) return tint;
            return Liquids.Registry != null && Liquids.Registry.TryGetValue(definition.LiquidId, out var liquid)
                ? new Color(liquid.color.r, liquid.color.g, liquid.color.b, .72f) : Color.white;
        }

        private static void Paint(Vector2Int cell)
        {
            var index = new Vector3Int(cell.x, cell.y, 0);
            Painted.TryGetValue(cell, out var previous);
            if (!TryGetAt(cell, out var state))
            {
                if (previous) previous.SetTile(index, null);
                Painted.Remove(cell);
                return;
            }
            var definition = state.Definition;
            var surface = SurfaceFor(definition.Options.Material);
            if (previous && previous != surface) previous.SetTile(index, null);
            Painted[cell] = surface;
            if (!SurfaceTiles.TryGetValue(definition.Id, out var tile))
            {
                if (!_defaultSprite)
                {
                    var texture = Texture2D.whiteTexture;
                    _defaultSprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height),
                        Vector2.one * .5f, texture.width);
                }
                tile = ScriptableObject.CreateInstance<Tile>();
                var image = definition.Options.Image;
                tile.sprite = image ? Sprite.Create(image, new Rect(0, 0, image.width, image.height), Vector2.one * .5f, image.width) :
                    definition.Options.Sprite ? definition.Options.Sprite : _defaultSprite;
                tile.color = ColorOf(definition);
                tile.colliderType = Tile.ColliderType.None;
                tile.flags = TileFlags.None;
                SurfaceTiles[definition.Id] = tile;
            }
            surface.SetTile(index, tile);
            var size = tile.sprite.bounds.size;
            float height = Mathf.Clamp(state.Amount / definition.Capacity, .08f, 1f);
            surface.SetTransformMatrix(index, Matrix4x4.TRS(new Vector3(0f, (height - 1f) / 2f), Quaternion.identity,
                new Vector3(1f / size.x, height / size.y, 1f)));
        }

        private static Tilemap SurfaceFor(Material material)
        {
            if (!material && _surface) return _surface;
            if (material && MaterialSurfaces.TryGetValue(material, out var known) && known) return known;
            if (!_surfaceRoot)
            {
                _surfaceRoot = new GameObject("SLA World Liquids", typeof(Grid));
                _surfaceRoot.transform.SetParent(_world.transform, false);
                _surfaceRoot.transform.position = _world.BlockToWorldPos(Vector2Int.zero) - Vector2.one * .5f;
            }
            var map = new GameObject(material ? "Material Surface" : "Surface", typeof(Tilemap), typeof(TilemapRenderer));
            map.transform.SetParent(_surfaceRoot.transform, false);
            var renderer = map.GetComponent<TilemapRenderer>();
            renderer.sortingOrder = 1;
            var surface = map.GetComponent<Tilemap>();
            if (!material) return _surface = surface;
            renderer.sharedMaterial = material;
            return MaterialSurfaces[material] = surface;
        }

        // SaveGame temporarily offsets biomeDepth for a same-layer save. Use the depth of the serialized file.
        internal static JObject CaptureForSave(int depth, bool checkpoint = false) =>
            ActiveWorld && Authority && _depth == depth && (checkpoint || TogetherWorldSave.WritesWorldFile) &&
            (Definitions.Count > 0 || Cells.Count > 0)
                ? Document(Cells.Keys.Where(Open).OrderBy(cell => cell.x).ThenBy(cell => cell.y), _revision) : null;

        internal static void StageSave(WorldGeneration world, JToken data)
        {
            _saveWorld = world;
            _saved = HasRows(data, CellLimit) ? (JObject)data : null;
        }

        internal static JObject CapturePage(long epoch, long cursor)
        {
            if (!Ready || !Authority) return null;
            if (epoch != _epoch || cursor > _revision) cursor = 0;
            var page = Changes.Where(pair => pair.Key > cursor).Take(PageSize).ToArray();
            return Document(page.Select(pair => pair.Value), page.Length > 0 ? page[page.Length - 1].Key : _revision);
        }

        private static JObject Document(IEnumerable<Vector2Int> keys, long cursor)
        {
            var rows = new JArray();
            foreach (var cell in keys)
            {
                Cells.TryGetValue(cell, out var row);
                rows.Add(new JArray(cell.x, cell.y, row.Id, row.Amount));
            }
            return new JObject { ["version"] = 1, ["depth"] = _depth, ["epoch"] = _epoch, ["cursor"] = cursor, ["cells"] = rows };
        }

        internal static bool ApplyPage(JToken data, ref long epoch, ref long cursor)
        {
            if (!Ready || Authority || !HasRows(data, PageSize) || !Integer(data["depth"], out long depth) || depth != _depth ||
                !Integer(data["epoch"], out long incomingEpoch) || incomingEpoch < epoch ||
                !Integer(data["cursor"], out long next) || next < 0 || (incomingEpoch == epoch && next < cursor)) return false;
            if (incomingEpoch != epoch)
            {
                Cells.Clear();
                NativeFluidRuntime.ClearMirrors();
                if (_surface) _surface.ClearAllTiles();
                foreach (var surface in MaterialSurfaces.Values)
                    if (surface) surface.ClearAllTiles();
                Painted.Clear();
            }
            ApplyRows((JArray)data["cells"], PageSize, validateTerrain: false);
            bool changed = incomingEpoch != epoch || next != cursor;
            epoch = incomingEpoch;
            cursor = next;
            return changed;
        }

        private static bool HasRows(JToken data, int bound) => data is JObject document &&
            Integer(document["version"], out long version) && version == 1 &&
            document["cells"] is JArray rows && rows.Count <= bound;

        private static void ApplyRows(JArray rows, int bound, bool validateTerrain)
        {
            var changedChunks = validateTerrain ? new HashSet<Vector2Int>() : null;
            foreach (var value in rows.Take(bound))
            {
                if (!(value is JArray row) || row.Count != 4 || !TryPosition(row, 0, out var position) || !InBounds(position)) continue;
                if (row[2].Type == JTokenType.Null) { Set(position, null, 0f); continue; }
                if (row[2].Type != JTokenType.String || !ValidKey((string)row[2]) ||
                    (row[3].Type != JTokenType.Float && row[3].Type != JTokenType.Integer) ||
                    !float.TryParse(row[3].ToString(Newtonsoft.Json.Formatting.None), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out float amount) || !ValidAmount(amount) || amount > 100000f ||
                    (Cells.Count >= CellLimit && !Cells.ContainsKey(position))) continue;
                if (validateTerrain && !Open(position) && !RestorePoolFootprint(position, (string)row[2], changedChunks)) continue;
                Set(position, (string)row[2], amount);
            }
            if (changedChunks != null)
                foreach (var chunk in changedChunks) _world.UpdateChunk(chunk);
        }

        private static bool RestorePoolFootprint(Vector2Int position, string id, HashSet<Vector2Int> changedChunks)
        {
            // The base game can regenerate terrain when reopening a single-player layer.
            // Saved pools were recorded only in open cells, so restore that footprint around retained pools.
            var manager = FluidManager.main;
            ushort block = _world.GetBlock(position);
            byte fluid = NativeFluidRuntime.ReadUnderlying(manager.fluid, position);
            if (!TryGetDefinition(id, out _) || block >= TileRuntime.NativeTileCount || fluid > 7) return false;
            if (block != 0)
            {
                _world.SetBlockNoUpdate(position, 0);
                changedChunks.Add(new Vector2Int(position.x / WorldGeneration.CHUNKSIZE, position.y / WorldGeneration.CHUNKSIZE));
            }
            if (fluid != 0) manager.SetLiquid(position.x, position.y, 0);
            return Open(position);
        }

        private static bool ValidKey(string id)
        {
            int colon = id.IndexOf(':');
            return colon > 0 && TileRuntime.ValidKey(id.Substring(0, colon)) && TileRuntime.ValidKey(id.Substring(colon + 1));
        }

        internal static bool TryPosition(JArray row, int offset, out Vector2Int position)
        {
            position = default;
            if (!Integer(row[offset], out long x) || !Integer(row[offset + 1], out long y) ||
                x < 0 || x > int.MaxValue || y < 0 || y > int.MaxValue) return false;
            position = new Vector2Int((int)x, (int)y);
            return true;
        }

        internal static bool Integer(JToken token, out long value)
        {
            value = 0;
            return token?.Type == JTokenType.Integer && long.TryParse(token.ToString(), out value);
        }

        private sealed class DrinkTimer { public float Latest; }
    }
}
