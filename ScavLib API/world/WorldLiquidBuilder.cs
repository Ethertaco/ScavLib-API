using System;
using System.Collections.Generic;
using System.Linq;
using ScavLib.content;
using UnityEngine;

namespace ScavLib.world
{
    /// <summary>Defines how a registered inventory liquid behaves as a pool in the world.</summary>
    public sealed class WorldLiquidBuilder
    {
        private readonly string _id, _owner;
        private readonly WorldLiquidOptions _options;
        private WorldLiquidDefinition _registered;

        private WorldLiquidBuilder(string id, string owner, string liquidId)
        {
            _id = id;
            _owner = owner;
            _options = new WorldLiquidOptions { LiquidId = liquidId };
        }

        public static WorldLiquidBuilder Create(string id, string owner, string liquidId) =>
            new WorldLiquidBuilder(id, owner, liquidId);

        /// <summary>Overrides the tooltip and optional surface sprite. The default color comes from the liquid.</summary>
        public WorldLiquidBuilder Surface(string name, string description = null, Color? tint = null, Sprite sprite = null)
        {
            _options.Name = name;
            _options.Description = description;
            _options.Tint = tint;
            _options.Sprite = sprite;
            return this;
        }

        public WorldLiquidBuilder Physics(float buoyancy = 0.6f, float drag = 0.915f, bool wet = true)
        {
            _options.Buoyancy = buoyancy;
            _options.Drag = drag;
            _options.Wet = wet;
            return this;
        }

        /// <summary>Controls whether the liquid's buoyancy and drag apply to bodies and their limbs.</summary>
        public WorldLiquidBuilder PushBodies(bool enabled = true) { _options.PushBodies = enabled; return this; }

        /// <summary>Controls per-second disinfection, slipping and loss of the native balance bar.</summary>
        public WorldLiquidBuilder MedicalExposure(float disinfect = 0f, float slip = 0f, float balanceDrain = 0f)
        {
            _options.Disinfect = disinfect;
            _options.Slip = slip;
            _options.BalanceDrain = balanceDrain;
            return this;
        }

        /// <summary>Uses a material and optional high-resolution image for this liquid's surface.</summary>
        public WorldLiquidBuilder SurfaceMaterial(Material material, Texture2D image = null)
        { _options.Material = material; _options.Image = image; return this; }

        /// <summary>Sets the capacity of each cell and optionally enables an inexhaustible source.</summary>
        public WorldLiquidBuilder Volume(float milliliters, bool inexhaustible = false)
        {
            _options.Capacity = milliliters;
            _options.Inexhaustible = inexhaustible;
            return this;
        }

        /// <summary>Moves each cell's volume with the original terrain fluid simulation.</summary>
        public WorldLiquidBuilder WithFlow(bool enabled = true)
        {
            _options.Flows = enabled;
            return this;
        }

        public WorldLiquidBuilder Interaction(bool drink = true, bool fill = true, string fillLiquidId = null,
            LiquidType.OnDrink onDrink = null)
        {
            _options.Drink = drink;
            _options.Fill = fill;
            _options.FillLiquidId = fillLiquidId;
            _options.OnDrink = onDrink;
            return this;
        }

        /// <summary>Sets the volume taken by the original drink action and by each automatic refill.</summary>
        public WorldLiquidBuilder NativeConsumption(float drinkMilliliters, float fillMilliliters)
        {
            _options.DrinkAmount = drinkMilliliters;
            _options.FillAmount = fillMilliliters;
            return this;
        }

        /// <summary>Chooses which interactions reduce the available volume of a finite pool.</summary>
        public WorldLiquidBuilder Depletion(bool onDrink = true, bool onFill = true)
        {
            _options.ConsumeDrink = onDrink;
            _options.ConsumeFill = onFill;
            return this;
        }

        /// <summary>Applies per-second changes while a player stands in the pool.</summary>
        public WorldLiquidBuilder Exposure(float wetness = 20f, float temperature = 0f, float sickness = 0f, float dirt = 0f)
        {
            _options.Wetness = wetness;
            _options.Temperature = temperature;
            _options.Sickness = sickness;
            _options.Dirt = dirt;
            return this;
        }

        /// <summary>Registers host-side callbacks for entering, touching and leaving this liquid.</summary>
        public WorldLiquidBuilder Contact(Action<WorldLiquidContact> enter = null, Action<WorldLiquidContact> stay = null,
            Action<WorldLiquidContact> exit = null)
        {
            _options.Enter = enter;
            _options.Stay = stay;
            _options.Exit = exit;
            return this;
        }

        /// <summary>Places bounded pools on open ground on the specified zero-based depths. Omit depths for all layers.</summary>
        public WorldLiquidBuilder Generate(int pools, int cellsPerPool, params int[] layers)
        {
            _options.Pools = pools;
            _options.CellsPerPool = cellsPerPool;
            _options.Layers = (int[])(layers ?? Array.Empty<int>()).Clone();
            return this;
        }

        public ContentRegistrationResult RegistrationResult { get; private set; }

        public bool Register(out WorldLiquidDefinition definition)
        {
            if (_registered != null) { definition = _registered; return true; }
            string owner = ContentRegistrationResult.ResolveOwner(_owner);
            var issue = Validate(owner).FirstOrDefault();
            string error = issue.Message == null ? null : $"{issue.Path}: {issue.Message}";
            if (error == null && !Liquids.Registry.ContainsKey(_options.LiquidId))
                error = $"liquidId: Unknown liquid '{_options.LiquidId}'. Register the liquid first.";
            if (error == null && _options.FillLiquidId != null && !Liquids.Registry.ContainsKey(_options.FillLiquidId))
                error = $"interaction.fillLiquidId: Unknown liquid '{_options.FillLiquidId}'.";
            if (error == null)
                error = WorldLiquidRuntime.Register(new WorldLiquidDefinition(owner + ":" + _id, _options.Copy()), out _registered);
            definition = _registered;
            RegistrationResult = error == null ? ContentRegistrationResult.Registered :
                ContentRegistrationResult.Failed("worldLiquid", _id, owner, error);
            return error == null;
        }

        internal ContentPreflightDefinition SnapshotForPreflight()
        {
            var snapshot = new ContentPreflightDefinition("worldLiquid", _id, _owner) { AlreadyAccepted = _registered != null };
            snapshot.WorldIssues = Validate(snapshot.Owner).ToArray();
            snapshot.WorldReferences = new[] { ("liquid", _options.LiquidId, "liquidId"),
                ("liquid", _options.FillLiquidId, "interaction.fillLiquidId") }
                .Where(reference => ContentRegistrationResult.IsValidId(reference.Item2)).ToArray();
            return snapshot;
        }

        private IEnumerable<(string Code, string Path, string Message)> Validate(string owner)
        {
            if (!TileRuntime.ValidKey(_id)) yield return ("InvalidId", "id", "Provide an ASCII ID.");
            if (!TileRuntime.ValidKey(owner)) yield return ("InvalidOwner", "owner", "Provide the registering mod's ASCII GUID.");
            if (!WorldLiquidRuntime.Available) yield return ("Unavailable", "runtime", "World liquid support is unavailable.");
            if (_registered != null) yield break;
            if (!ContentRegistrationResult.IsValidId(_options.LiquidId))
                yield return ("InvalidReference", "liquidId", "Provide a liquid ID.");
            if (_options.FillLiquidId != null && !ContentRegistrationResult.IsValidId(_options.FillLiquidId))
                yield return ("InvalidReference", "interaction.fillLiquidId", "Provide a liquid ID.");
            if (!WorldLiquidRuntime.ValidAmount(_options.Capacity) || _options.Capacity > 100000f)
                yield return ("InvalidVolume", "volume", "Capacity must be above 0 and at most 100000 mL.");
            if (!(_options.DrinkAmount > 0f && _options.DrinkAmount <= 100000f))
                yield return ("InvalidVolume", "interaction.drinkAmount", "Use a positive volume up to 100000 mL.");
            if (!(_options.FillAmount > 0f && _options.FillAmount <= 100000f))
                yield return ("InvalidVolume", "interaction.fillAmount", "Use a positive volume up to 100000 mL.");
            if (!PlaceableRuntime.IsFinite(_options.Buoyancy) || _options.Buoyancy < 0f || _options.Buoyancy > 10f)
                yield return ("InvalidBuoyancy", "physics.buoyancy", "Use a value from 0 to 10.");
            if (!(_options.Drag >= 0f && _options.Drag <= 1f))
                yield return ("InvalidDrag", "physics.drag", "Use a value from 0 to 1.");
            if (_options.Tint is Color tint && !new[] { tint.r, tint.g, tint.b, tint.a }.All(value => value >= 0f && value <= 1f))
                yield return ("InvalidTint", "surface.tint", "Use channels between 0 and 1.");
            if (!new[] { _options.Wetness, _options.Temperature, _options.Sickness, _options.Dirt }.All(PlaceableRuntime.IsFinite))
                yield return ("InvalidExposure", "exposure", "Exposure rates must be finite.");
            if (!new[] { _options.Disinfect, _options.Slip, _options.BalanceDrain }.All(value => value >= 0f && PlaceableRuntime.IsFinite(value)))
                yield return ("InvalidExposure", "medicalExposure", "Use finite, nonnegative rates.");
            if (_options.Layers != null && (_options.Pools < 1 || _options.Pools > 128 ||
                _options.CellsPerPool < 1 || _options.CellsPerPool > 128 || _options.Layers.Any(depth => depth < 0)))
                yield return ("InvalidGeneration", "generation", "Use 1 to 128 pools and cells per pool, on zero-based depths.");
        }
    }

    public sealed class WorldLiquidDefinition
    {
        internal WorldLiquidDefinition(string id, WorldLiquidOptions options)
        {
            Id = id;
            Owner = id.Substring(0, id.IndexOf(':'));
            Options = options;
        }
        internal WorldLiquidOptions Options { get; }
        public string Id { get; }
        public string Owner { get; }
        public string LiquidId => Options.LiquidId;
        public string Name => Options.Name ?? Id;
        public string Description => Options.Description ?? string.Empty;
        public Color Tint => WorldLiquidRuntime.ColorOf(this);
        public float Buoyancy => Options.Buoyancy;
        public float Drag => Options.Drag;
        public bool IsWet => Options.Wet;
        public float Capacity => Options.Capacity;
        public bool Inexhaustible => Options.Inexhaustible;

        public bool TryPlace(Vector2Int cell, out string error) => TryPlace(cell, Capacity, out error);
        public bool TryPlace(Vector2Int cell, float milliliters, out string error) =>
            WorldLiquidRuntime.TryPlace(this, cell, milliliters, out error);
        public int FloodFill(Vector2Int origin, int maxCells = 32) => WorldLiquidRuntime.FloodFill(this, origin, maxCells);
        public bool TryRemove(Vector2Int cell) => WorldLiquidRuntime.TryRemove(this, cell);
    }

    public readonly struct WorldLiquidState
    {
        internal WorldLiquidState(WorldLiquidDefinition definition, Vector2Int cell, float amount)
        { Definition = definition; Cell = cell; Amount = amount; }
        public WorldLiquidDefinition Definition { get; }
        public Vector2Int Cell { get; }
        public float Amount { get; }
    }

    public readonly struct WorldLiquidContact
    {
        internal WorldLiquidContact(Body body, WorldLiquidState liquid, float seconds)
        { Body = body; Liquid = liquid; Seconds = seconds; }
        public Body Body { get; }
        public WorldLiquidState Liquid { get; }
        public float Seconds { get; }
    }

    /// <summary>Queries pools on either peer. Changes and scripted transfers run on the host or in single player.</summary>
    public static class WorldLiquids
    {
        /// <summary>Returns the registered pools in stable ID order.</summary>
        public static IReadOnlyList<WorldLiquidDefinition> GetDefinitions() => WorldLiquidRuntime.GetDefinitions();
        public static bool TryGetDefinition(string id, out WorldLiquidDefinition definition) => WorldLiquidRuntime.TryGetDefinition(id, out definition);
        public static bool TryGetAt(Vector2Int cell, out WorldLiquidState state) => WorldLiquidRuntime.TryGetAt(cell, out state);
        public static IReadOnlyList<WorldLiquidState> GetCells(WorldLiquidDefinition definition = null) =>
            WorldLiquidRuntime.GetCells(definition);

        /// <summary>Reads the local fluid byte, including SLA pool aliases. Zero means empty.</summary>
        public static bool TryGetNativeBlockIndex(Vector2Int cell, out byte index) => NativeFluidRuntime.TryReadWithPool(cell, out index);

        /// <summary>Resolves a native fluid, CUCoreLib tile or SLA pool ID to a local byte.</summary>
        public static bool TryGetNativeBlockIndex(string id, out byte index) => NativeFluidRuntime.TryGetIndex(id, out index);

        /// <summary>Resolves a fluid byte to its stable ID. CUCoreLib tile IDs have a ccl: prefix.</summary>
        public static bool TryGetNativeBlockId(byte index, out string id) => NativeFluidRuntime.TryGetId(index, out id);

        /// <summary>Resolves the inventory liquid used when filling a container from a native fluid cell.</summary>
        public static bool TryGetNativeFillLiquidId(byte index, out string id) => NativeFluidRuntime.TryGetFillId(index, out id);

        /// <summary>Writes a fluid byte on the authority. Zero clears the cell.</summary>
        public static bool TrySetNativeBlock(Vector2Int cell, byte index, out string error) =>
            NativeFluidRuntime.TryWrite(cell, index, out error);
        public static float TryDrink(Vector2Int cell, Body body, float milliliters = 200f) => WorldLiquidRuntime.Drink(cell, body, milliliters);
        public static float TryFill(Vector2Int cell, WaterContainerItem container, float milliliters = 200f) =>
            WorldLiquidRuntime.Fill(cell, container, milliliters);
    }

    internal sealed class WorldLiquidOptions
    {
        internal bool Flows;
        internal string LiquidId, FillLiquidId, Name, Description;
        internal Sprite Sprite;
        internal Material Material;
        internal Texture2D Image;
        internal Color? Tint;
        internal float Buoyancy = .6f, Drag = .915f, Capacity = 200f, Wetness = 20f, Temperature, Sickness, Dirt;
        internal float DrinkAmount = 200f, FillAmount = 200f;
        internal bool ConsumeDrink = true, ConsumeFill = true;
        internal bool Wet = true, Drink = true, Fill = true, Inexhaustible;
        internal bool PushBodies = true;
        internal float Disinfect, Slip, BalanceDrain;
        internal LiquidType.OnDrink OnDrink;
        internal Action<WorldLiquidContact> Enter, Stay, Exit;
        internal int Pools, CellsPerPool;
        internal int[] Layers;
        internal WorldLiquidOptions Copy() => (WorldLiquidOptions)MemberwiseClone();
    }
}
