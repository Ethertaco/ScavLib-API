using System;
using System.Collections.Generic;
using System.Linq;
using ScavLib.assets;
using UnityEngine;

namespace ScavLib.world
{
    public enum BuildingPlacementSource
    {
        Direct,
        Structure,
        WorldGeneration
    }

    /// <summary>Terrain and support face at a prospective building site.</summary>
    public readonly struct BuildingPlacementContext
    {
        internal BuildingPlacementContext(WorldGeneration world, Vector2Int anchor, PlaceableSurface surface,
            BuildingPlacementSource source)
        {
            World = world;
            Anchor = anchor;
            Surface = surface;
            Source = source;
        }

        public WorldGeneration World { get; }
        public int Depth => World.biomeDepth;
        public Vector2Int Anchor { get; }
        public Vector2Int OpenCell => Anchor + PlaceableRuntime.Normal(Surface);
        public PlaceableSurface Surface { get; }
        public BuildingPlacementSource Source { get; }
    }

    public sealed partial class PlaceableObjectBuilder
    {
        private PlaceableBuildingOptions _building;
        private PlaceableBuildingOptions Building => _building ?? (_building = new PlaceableBuildingOptions());

        /// <summary>Checks eligible mounting faces against the mod's terrain rules on the world authority.</summary>
        /// <remarks>The check may run at multiple sites. Use it to inspect terrain without changing world state.</remarks>
        public PlaceableObjectBuilder RequirePlacement(Func<BuildingPlacementContext, bool> check)
        {
            Building.Placement = check ?? throw new ArgumentNullException(nameof(check));
            return this;
        }

        /// <summary>Places up to count buildings per new layer, on the selected faces and zero-based depths.</summary>
        /// <remarks>Omit depths to allow all layers. Replaces any previous generation rule on the builder.</remarks>
        public PlaceableObjectBuilder GenerateOnLayers(PlaceableSurface faces, int count, params int[] depths)
        {
            Building.Generation = new BuildingGeneration(faces, depths, count, null, null);
            return this;
        }

        /// <summary>Samples a density per native chunk on new layers. Fractional counts are probabilities.</summary>
        /// <remarks>Omit depths to allow all layers. Replaces any previous generation rule on the builder.</remarks>
        public PlaceableObjectBuilder GenerateInChunks(PlaceableSurface faces, float minPerChunk,
            float maxPerChunk, params int[] depths)
        {
            Building.Generation = new BuildingGeneration(faces, depths, null, minPerChunk, maxPerChunk);
            return this;
        }

        /// <summary>Generates freestanding pods at terrain impacts, clearing a circular footprint.</summary>
        public PlaceableObjectBuilder GenerateAsDropPod(int count, int craterRadius = 3, params int[] depths)
        {
            Building.Generation = new BuildingGeneration(PlaceableSurface.Floor, depths, count, null, null, craterRadius);
            return this;
        }

        /// <summary>Lets generated instances flip vertically. The selected pose persists across save and Together.</summary>
        public PlaceableObjectBuilder WithRandomVerticalFlip(bool enabled = true)
        {
            Building.RandomVerticalFlip = enabled;
            return this;
        }

        /// <summary>Enables Unity 2D physics. Dynamic and kinematic bodies can move away from the mounting tile.</summary>
        public PlaceableObjectBuilder WithRigidbody(RigidbodyType2D type = RigidbodyType2D.Dynamic,
            float mass = 1f, float gravityScale = 1f, RigidbodyConstraints2D constraints = RigidbodyConstraints2D.None)
        {
            Building.Rigidbody = new BuildingRigidbody(type, mass, gravityScale, constraints);
            return this;
        }

        /// <summary>Lets this dynamic building wound a player once using the original falling-crate collision effect.</summary>
        public PlaceableObjectBuilder WithImpactDamage(bool enabled = true)
        {
            Building.ImpactDamage = enabled;
            return this;
        }

        /// <summary>Warms nearby living players towards a temperature at a rate in degrees Celsius per second.</summary>
        public PlaceableObjectBuilder WithHeat(float radius, float degreesPerSecond, float targetTemperature,
            bool onlyWhileOn = false)
        {
            Building.Heat = new BuildingHeat(radius, degreesPerSecond, targetTemperature, onlyWhileOn);
            return this;
        }

        /// <summary>Plays a positional clip on accepted damage, including a hit that destroys the building.</summary>
        public PlaceableObjectBuilder WithHitSound(AudioClip clip)
        {
            Building.HitSound = clip;
            Building.HitSoundAsset = null;
            Building.HasHitSound = true;
            return this;
        }

        /// <summary>Plays a registered positional sound on accepted damage and shares the event with Together peers.</summary>
        public PlaceableObjectBuilder WithHitSoundAsset(ModAsset<AudioClip> sound)
        {
            Building.HitSoundAsset = sound ?? throw new ArgumentNullException(nameof(sound));
            Building.HitSound = null;
            Building.HasHitSound = true;
            return this;
        }

        /// <summary>Plays a registered clip when a contact or timed trap resolves its effect.</summary>
        public PlaceableObjectBuilder WithTriggerSound(ModAsset<AudioClip> sound)
        {
            Building.TriggerSound = sound ?? throw new ArgumentNullException(nameof(sound));
            return this;
        }

        /// <summary>Plays a registered clip when a timed trap starts its countdown.</summary>
        public PlaceableObjectBuilder WithArmedSound(ModAsset<AudioClip> sound)
        {
            Building.ArmedSound = sound ?? throw new ArgumentNullException(nameof(sound));
            return this;
        }

        /// <summary>Loops sprite frames at the supplied rate.</summary>
        public PlaceableObjectBuilder WithAnimation(float framesPerSecond, params Sprite[] frames) =>
            WithAnimation(framesPerSecond, false, frames);

        /// <summary>Loops sprite frames at the supplied rate, optionally while the building's switch is on.</summary>
        public PlaceableObjectBuilder WithAnimation(float framesPerSecond, bool onlyWhileOn, params Sprite[] frames)
        {
            Building.Animation = new BuildingAnimation(framesPerSecond, onlyWhileOn, frames);
            return this;
        }

        /// <summary>Uses the same registered frame sequence as other objects or mod UI.</summary>
        public PlaceableObjectBuilder WithAnimation(SpriteAnimation animation, bool onlyWhileOn = false)
        {
            Building.Animation = new BuildingAnimation(animation ?? throw new ArgumentNullException(nameof(animation)), onlyWhileOn);
            return this;
        }

        /// <summary>Plays one overlay sequence at the trap when its effect resolves, including consumed traps.</summary>
        public PlaceableObjectBuilder WithTriggerAnimation(SpriteAnimation animation)
        {
            Building.TriggerAnimation = animation ?? throw new ArgumentNullException(nameof(animation));
            return this;
        }

        private IEnumerable<(string Code, string Path, string Message)> ValidateBuilding(PlaceableSurface surfaces,
            bool breakable, bool trap, bool hasToggle)
        {
            var building = _registered == null ? _building : _registered.Building;
            if (building == null) yield break;
            var generation = building.Generation;
            if (generation != null)
            {
                if (generation.Faces == 0 || (generation.Faces & ~surfaces) != 0)
                    yield return ("InvalidBuildingGeneration", "generation.surfaces", "Choose mounting faces supported by the building.");
                if (generation.Depths.Any(depth => depth < 0))
                    yield return ("InvalidBuildingGeneration", "generation.depths", "Layer depths must be zero or greater.");
                if (generation.LayerCount <= 0)
                    yield return ("InvalidBuildingGeneration", "generation.count", "The per-layer count must be positive.");
                if (generation.CraterRadius.HasValue && (generation.CraterRadius < 1 || generation.CraterRadius > 12))
                    yield return ("InvalidBuildingGeneration", "generation.craterRadius", "Choose a radius from 1 to 12 cells.");
                if (generation.Min.HasValue && !IsNonnegative(generation.Min.Value))
                    yield return ("InvalidBuildingGeneration", "generation.minPerChunk", "The minimum must be finite and nonnegative.");
                if (generation.Max.HasValue && (!IsPositive(generation.Max.Value) || generation.Max < generation.Min))
                    yield return ("InvalidBuildingGeneration", "generation.maxPerChunk", "The maximum must be finite, positive, and at least the minimum.");
            }
            if (building.Rigidbody is BuildingRigidbody body)
            {
                if (!Enum.IsDefined(typeof(RigidbodyType2D), body.Type) || (trap && body.Type != RigidbodyType2D.Static))
                    yield return ("InvalidRigidbody", "rigidbody.type", "Choose a supported body type. Traps with a fixed support require a static body.");
                if (!IsPositive(body.Mass))
                    yield return ("InvalidRigidbody", "rigidbody.mass", "Mass must be finite and positive.");
                if (!PlaceableRuntime.IsFinite(body.GravityScale))
                    yield return ("InvalidRigidbody", "rigidbody.gravityScale", "Gravity scale must be finite.");
                if ((body.Constraints & ~RigidbodyConstraints2D.FreezeAll) != 0)
                    yield return ("InvalidRigidbody", "rigidbody.constraints", "Choose supported Unity 2D constraints.");
            }
            if (building.ImpactDamage && (building.Rigidbody?.Type != RigidbodyType2D.Dynamic ||
                (_registered == null ? _collision : _registered.Collision)?.IsTrigger == true))
                yield return ("InvalidImpactDamage", "impactDamage", "Use a dynamic rigidbody and a solid collider.");
            if (building.Heat is BuildingHeat heat)
            {
                if (!IsPositive(heat.Radius))
                    yield return ("InvalidHeat", "heat.radius", "Radius must be finite and positive.");
                if (!IsPositive(heat.DegreesPerSecond))
                    yield return ("InvalidHeat", "heat.degreesPerSecond", "The rate must be finite and positive.");
                if (!PlaceableRuntime.IsFinite(heat.TargetTemperature))
                    yield return ("InvalidHeat", "heat.targetTemperature", "The target must be finite.");
                if (heat.OnlyWhileOn && !hasToggle)
                    yield return ("MissingToggle", "heat.onlyWhileOn", "Configure a building switch with AsToggle.");
            }
            if (building.HasHitSound)
            {
                if (building.HitSound == null && building.HitSoundAsset == null)
                    yield return ("MissingHitSound", "hitSound", "Provide an available audio clip.");
                if (!breakable)
                    yield return ("MissingDurability", "hitSound", "Configure durability to use a hit sound.");
            }
            if (building.TriggerSound != null && !trap)
                yield return ("MissingTrap", "triggerSound", "Configure a contact or timed trap.");
            if (building.ArmedSound != null && (_registered == null ? _trap : _registered.Trap) == null)
                yield return ("MissingTrap", "armedSound", "Configure a timed trap.");
            var audioIds = new Dictionary<(string, string), ModAsset<AudioClip>>();
            foreach (var (field, sound) in building.Sounds())
            {
                var issue = sound.Check();
                if (issue != null) yield return (issue.Code, field + "." + issue.Path, issue.Message);
                var key = (sound.Owner, sound.Id);
                if (audioIds.TryGetValue(key, out var first) && !ReferenceEquals(sound, first))
                    yield return ("IdConflict", field + ".id", $"A different sound also uses '{sound.Owner}:{sound.Id}'.");
                audioIds[key] = sound;
            }
            if (building.Animation is BuildingAnimation animation)
            {
                if (animation.Frames != null)
                {
                    if (!IsPositive(animation.FramesPerSecond) || !IsPositive(1f / animation.FramesPerSecond))
                        yield return ("InvalidAnimation", "animation.framesPerSecond", "The frame rate must give a finite, positive frame duration.");
                    if (animation.Frames.Length == 0)
                        yield return ("MissingSprite", "animation.frames", "Provide at least one animation frame.");
                    for (int i = 0; i < animation.Frames.Length; i++)
                        if (animation.Frames[i] == null)
                            yield return ("MissingSprite", $"animation.frames[{i}]", "Provide an available frame sprite.");
                }
                else
                    foreach (var issue in ValidateClip(animation.Clip, "animation")) yield return issue;
                if (animation.OnlyWhileOn && !hasToggle)
                    yield return ("MissingToggle", "animation.onlyWhileOn", "Configure a building switch with AsToggle.");
            }
            if (building.TriggerAnimation != null)
            {
                if (!trap) yield return ("MissingTrap", "triggerAnimation", "Configure a contact or timed trap.");
                foreach (var issue in ValidateClip(building.TriggerAnimation, "triggerAnimation")) yield return issue;
            }
        }

        private static IEnumerable<(string Code, string Path, string Message)> ValidateClip(SpriteAnimation animation, string field)
        {
            for (int i = 0; i < animation.Frames.Count; i++)
                if (animation.Frames[i].Sprite == null)
                    yield return ("MissingSprite", $"{field}.frames[{i}]", "The animation frame is unavailable.");
        }
    }

    internal sealed class PlaceableBuildingOptions
    {
        internal Func<BuildingPlacementContext, bool> Placement;
        internal BuildingGeneration Generation;
        internal bool RandomVerticalFlip;
        internal bool ImpactDamage;
        internal BuildingRigidbody? Rigidbody;
        internal BuildingHeat? Heat;
        internal bool HasHitSound;
        internal AudioClip HitSound;
        internal ModAsset<AudioClip> HitSoundAsset;
        internal ModAsset<AudioClip> TriggerSound;
        internal ModAsset<AudioClip> ArmedSound;
        internal BuildingAnimation Animation;
        internal SpriteAnimation TriggerAnimation;

        internal PlaceableBuildingOptions Copy()
        {
            var copy = (PlaceableBuildingOptions)MemberwiseClone();
            copy.Animation = Animation?.Compile();
            return copy;
        }

        internal IEnumerable<(string Field, ModAsset<AudioClip> Sound)> Sounds()
        {
            if (HitSoundAsset != null) yield return ("hitSound", HitSoundAsset);
            if (ArmedSound != null) yield return ("armedSound", ArmedSound);
            if (TriggerSound != null) yield return ("triggerSound", TriggerSound);
        }
    }

    internal sealed class BuildingGeneration
    {
        internal readonly PlaceableSurface Faces;
        internal readonly int[] Depths;
        internal readonly int? LayerCount;
        internal readonly float? Min;
        internal readonly float? Max;
        internal readonly int? CraterRadius;

        internal BuildingGeneration(PlaceableSurface faces, int[] depths, int? layerCount, float? min, float? max, int? craterRadius = null)
        {
            Faces = faces;
            Depths = depths?.ToArray() ?? Array.Empty<int>();
            LayerCount = layerCount;
            Min = min;
            Max = max;
            CraterRadius = craterRadius;
        }
    }

    internal readonly struct BuildingRigidbody
    {
        internal readonly RigidbodyType2D Type;
        internal readonly float Mass;
        internal readonly float GravityScale;
        internal readonly RigidbodyConstraints2D Constraints;

        internal BuildingRigidbody(RigidbodyType2D type, float mass, float gravityScale, RigidbodyConstraints2D constraints)
        {
            Type = type;
            Mass = mass;
            GravityScale = gravityScale;
            Constraints = constraints;
        }
    }

    internal readonly struct BuildingHeat
    {
        internal readonly float Radius;
        internal readonly float DegreesPerSecond;
        internal readonly float TargetTemperature;
        internal readonly bool OnlyWhileOn;

        internal BuildingHeat(float radius, float degreesPerSecond, float targetTemperature, bool onlyWhileOn)
        {
            Radius = radius;
            DegreesPerSecond = degreesPerSecond;
            TargetTemperature = targetTemperature;
            OnlyWhileOn = onlyWhileOn;
        }
    }

    internal sealed class BuildingAnimation
    {
        internal readonly float FramesPerSecond;
        internal readonly bool OnlyWhileOn;
        internal readonly Sprite[] Frames;
        internal readonly SpriteAnimation Clip;

        internal BuildingAnimation(float framesPerSecond, bool onlyWhileOn, Sprite[] frames)
        {
            FramesPerSecond = framesPerSecond;
            OnlyWhileOn = onlyWhileOn;
            Frames = frames?.ToArray() ?? Array.Empty<Sprite>();
        }

        internal BuildingAnimation(SpriteAnimation clip, bool onlyWhileOn)
        {
            Clip = clip;
            OnlyWhileOn = onlyWhileOn;
        }

        internal BuildingAnimation Compile() => Clip != null ? this :
            new BuildingAnimation(SpriteAnimation.FromUniformFrames(FramesPerSecond, Frames), OnlyWhileOn);
    }
}
