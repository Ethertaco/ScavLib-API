using System;
using System.Collections.Generic;
using System.Linq;
using ScavLib.content;
using UnityEngine;

namespace ScavLib.world
{
    /// <summary>Mounting faces, named for the direction the object faces away from its support.</summary>
    [Flags]
    public enum PlaceableSurface
    {
        Floor = 1,
        LeftWall = 2,
        RightWall = 4,
        Ceiling = 8
    }

    /// <summary>Defines a world object, including mounting, interaction and destruction behaviour.</summary>
    public sealed partial class PlaceableObjectBuilder
    {
        private readonly string _id;
        private readonly string _owner;
        private readonly bool _contactRequired;
        private string _name;
        private Sprite _sprite;
        private Sprite _activeSprite;
        private Vector2 _sensor = new Vector2(1f, 0.65f);
        private float _cooldown;
        private Func<Limb, bool> _contact;
        private Sprite _onSprite;
        private Action<PlacedWorldObject, Body, bool> _onToggled;
        private PlaceableSurface _surfaces = PlaceableSurface.Floor;
        private PlaceableCollision _collision;
        private float? _maxHealth;
        private readonly List<PlaceableDrop> _drops = new List<PlaceableDrop>();
        private readonly List<Type> _components = new List<Type>();
        private PlaceableInteraction _interaction;
        private Action<PlacedWorldObject> _onDestroyed;
        private PlaceableTrap _trap;
        private PlaceableObjectDefinition _registered;

        private PlaceableObjectBuilder(string id, string owner, bool contactRequired = false)
        {
            _id = id;
            _owner = owner;
            _contactRequired = contactRequired;
        }

        public static PlaceableObjectBuilder Create(string id, string owner) => new PlaceableObjectBuilder(id, owner);

        internal static PlaceableObjectBuilder CreateContactTrap(string id, string owner) =>
            new PlaceableObjectBuilder(id, owner, contactRequired: true);

        private string Kind => _contactRequired || _trap != null ? "trap" : "placeable";

        internal PlaceableObjectBuilder ConfigureTrap(PlaceableTrap trap)
        {
            _trap = trap;
            return this;
        }

        public PlaceableObjectBuilder Display(string name, Sprite sprite)
        {
            _name = name;
            _sprite = sprite;
            return this;
        }

        /// <summary>Allows mounting on the specified faces. The default is Floor.</summary>
        public PlaceableObjectBuilder OnSurfaces(PlaceableSurface surfaces) { _surfaces = surfaces; return this; }

        /// <summary>Adds a box collider using coordinates local to the displayed sprite.</summary>
        public PlaceableObjectBuilder WithCollision(Vector2 size, Vector2 offset = default, bool isTrigger = false)
        {
            _collision = new PlaceableCollision(size, offset, isTrigger);
            return this;
        }

        /// <summary>Makes the object breakable. Without a box, a sprite-sized box is used.</summary>
        public PlaceableObjectBuilder WithDurability(float maxHealth) { _maxHealth = maxHealth; return this; }

        /// <summary>Spawns the specified number of items on the authority when damage destroys the object.</summary>
        /// <param name="id">The item ID used by the game's spawn API.</param>
        /// <param name="count">The number of individual items to spawn.</param>
        /// <param name="condition">The starting condition of each item, from 0 to 1.</param>
        /// <param name="chance">The chance to spawn the entire group, from 0 to 1.</param>
        public PlaceableObjectBuilder DropsItem(string id, int count = 1, float condition = 1f, float chance = 1f)
        {
            _drops.Add(new PlaceableDrop(id, count, condition, chance));
            return this;
        }

        /// <summary>Attaches this Unity component to each instance, including remote replicas.</summary>
        /// <remarks>Component fields are local. Built-in placeable state is saved and synced by SLA.</remarks>
        public PlaceableObjectBuilder WithComponent<T>() where T : MonoBehaviour
        {
            _components.Add(typeof(T));
            return this;
        }

        /// <summary>Offers the game interaction control and runs the effect once on the authority.</summary>
        public PlaceableObjectBuilder OnUse(Action<PlacedWorldObject, Body> effect, string prompt = "Use", float reach = 3f)
        {
            _interaction = new PlaceableInteraction(effect ?? throw new ArgumentNullException(nameof(effect)), prompt, reach);
            return this;
        }

        /// <summary>Runs after destruction by damage on the authority, before retiring the object.</summary>
        public PlaceableObjectBuilder OnDestroyed(Action<PlacedWorldObject> effect)
        {
            _onDestroyed = effect ?? throw new ArgumentNullException(nameof(effect));
            return this;
        }

        /// <summary>Configures a sensor centred on the exposed side of the supporting tile.</summary>
        public PlaceableObjectBuilder ContactArea(Vector2 size) { _sensor = size; return this; }

        /// <summary>Runs the effect on the authority. Return true to activate the object and consume its cooldown.</summary>
        public PlaceableObjectBuilder OnContact(Func<Limb, bool> effect, float cooldown, Sprite activeSprite = null) =>
            ConfigureContact(effect ?? throw new ArgumentNullException(nameof(effect)), cooldown, activeSprite);

        internal PlaceableObjectBuilder ConfigureContact(Func<Limb, bool> effect, float cooldown, Sprite activeSprite)
        {
            _contact = effect;
            _cooldown = cooldown;
            _activeSprite = activeSprite;
            return this;
        }

        /// <summary>Adds a switch with saved state and the game's interaction control.</summary>
        public PlaceableObjectBuilder AsToggle(Sprite onSprite) => AsToggle(onSprite, KeepToggleState);

        /// <summary>Adds a switch that starts off and can be used with the game's item interaction control.</summary>
        /// <remarks>The effect receives the acting player and new state on the authority only. Load and sync do not replay it.</remarks>
        public PlaceableObjectBuilder AsToggle(Sprite onSprite, Action<PlacedWorldObject, Body, bool> onToggled)
        {
            _onToggled = onToggled ?? throw new ArgumentNullException(nameof(onToggled));
            _onSprite = onSprite;
            return this;
        }

        private static void KeepToggleState(PlacedWorldObject instance, Body player, bool isOn) { }

        public ContentRegistrationResult RegistrationResult { get; private set; }

        internal ContentPreflightDefinition SnapshotForPreflight()
        {
            var snapshot = new ContentPreflightDefinition(Kind, _id, _owner) { AlreadyAccepted = _registered != null };
            snapshot.WorldIssues = ValidateFields(snapshot.Owner).ToArray();
            snapshot.WorldDropIds = (_registered?.Drops ?? _drops.ToArray()).Select(drop => drop.Id).ToArray();
            var building = _registered == null ? _building : _registered.Building;
            if (building != null)
                snapshot.AssetReferences = building.Sounds().Select(sound =>
                    (sound.Sound.Owner, sound.Sound.Id, sound.Field + ".id", (object)sound.Sound)).ToArray();
            return snapshot;
        }

        public bool Register(out PlaceableObjectDefinition definition)
        {
            if (ContentReloadTransaction.RegistrationBatch is ContentReloadBatch batch)
            {
                definition = batch.StagePlaceable(this);
                RegistrationResult = ContentRegistrationResult.Pending.ForContent("placeable", _id, batch.Owner);
                return true;
            }
            ContentReloadTransaction.RequirePublication();
            if (_registered != null) { definition = _registered; return true; }
            string owner = ContentRegistrationResult.ResolveOwner(_owner);
            var issue = ValidateFields(owner).FirstOrDefault();
            string error = issue.Message == null ? null : $"{issue.Path}: {issue.Message}";

            if (error == null)
            {
                string qualifiedId = QualifyId(owner, _id);
                var value = BuildDefinition(owner);
                if (PlaceableRuntime.Register(value))
                {
                    _registered = value;
                    if (value.Building != null)
                        foreach (var (_, sound) in value.Building.Sounds()) sound.PublishLoaded();
                }
                else error = "id: " + OccupiedIdMessage(qualifiedId);
            }

            RegistrationResult = error == null ? ContentRegistrationResult.Registered :
                ContentRegistrationResult.Failed(Kind, _id, owner, error);
            definition = _registered;
            return definition != null;
        }

        internal PlaceableObjectDefinition BuildDefinition(string owner) => new PlaceableObjectDefinition(QualifyId(owner, _id),
            _name ?? _id, _sprite, _activeSprite, _sensor, _cooldown, _contact, _onSprite, _onToggled, _surfaces,
            _collision, _maxHealth, _drops.ToArray(), _components.ToArray(), _interaction, _onDestroyed, _trap, _building?.Copy());

        internal static string QualifyId(string owner, string id) => owner + ":" + id;

        internal static string OccupiedIdMessage(string qualifiedId) => $"'{qualifiedId}' is already registered in SLA.";

        private IEnumerable<(string Code, string Path, string Message)> ValidateFields(string owner)
        {
            if (!ContentRegistrationResult.IsSimpleId(_id)) yield return ("InvalidId", "id", "Use a non-empty ASCII ID with letters, digits, dots, underscores, or hyphens.");
            if (string.IsNullOrEmpty(owner)) yield return ("MissingOwner", "owner", ContentRegistrationResult.MissingOwnerError);
            else if (!ContentRegistrationResult.IsSimpleId(owner)) yield return ("InvalidOwner", "owner", "Use the registering mod's ASCII GUID.");

            var sprite = _registered == null ? _sprite : _registered.Sprite;
            if (ReferenceEquals(sprite, null)) yield return ("MissingSprite", "sprite", "Provide a display sprite.");
            else if (sprite == null) yield return ("UnavailableResource", "sprite", "The assigned display sprite is no longer available.");

            if ((_registered == null ? _onToggled : _registered.OnToggled) != null)
            {
                var onSprite = _registered == null ? _onSprite : _registered.OnSprite;
                if (ReferenceEquals(onSprite, null)) yield return ("MissingSprite", "onSprite", "Provide a sprite for the on state.");
                else if (onSprite == null) yield return ("UnavailableResource", "onSprite", "The assigned on sprite is no longer available.");
            }

            var sensor = _registered?.Sensor ?? _sensor;
            if (!PlaceableRuntime.IsFinite(sensor.x) || sensor.x <= 0f)
                yield return ("InvalidContactArea", "contactArea.x", "Contact area width must be finite and positive.");
            if (!PlaceableRuntime.IsFinite(sensor.y) || sensor.y <= 0f)
                yield return ("InvalidContactArea", "contactArea.y", "Contact area height must be finite and positive.");
            float cooldown = _registered?.Cooldown ?? _cooldown;
            if (!PlaceableRuntime.IsFinite(cooldown) || cooldown < 0f)
                yield return ("InvalidCooldown", "cooldown", "Cooldown must be finite and nonnegative.");
            if (_contactRequired && _contact == null) yield return ("MissingContact", "onContact", "Provide a contact effect.");

            const PlaceableSurface allowed = PlaceableSurface.Floor | PlaceableSurface.LeftWall |
                PlaceableSurface.RightWall | PlaceableSurface.Ceiling;
            var surfaces = _registered?.Surfaces ?? _surfaces;
            if (surfaces == 0 || (surfaces & ~allowed) != 0)
                yield return ("InvalidSurfaces", "surfaces", "Choose at least one supported mounting face.");

            var collision = _registered == null ? _collision : _registered.Collision;
            if (collision != null)
            {
                if (!IsPositive(collision.Size.x))
                    yield return ("InvalidCollider", "collision.size.x", "Collider width must be finite and positive.");
                if (!IsPositive(collision.Size.y))
                    yield return ("InvalidCollider", "collision.size.y", "Collider height must be finite and positive.");
                if (!PlaceableRuntime.IsFinite(collision.Offset.x))
                    yield return ("InvalidCollider", "collision.offset.x", "Collider offset must be finite.");
                if (!PlaceableRuntime.IsFinite(collision.Offset.y))
                    yield return ("InvalidCollider", "collision.offset.y", "Collider offset must be finite.");
            }

            var health = _registered == null ? _maxHealth : _registered.MaxHealth;
            if (health.HasValue && !IsPositive(health.Value))
                yield return ("InvalidDurability", "durability", "Health must be finite and positive.");
            if (health.HasValue && collision?.IsTrigger == true)
                yield return ("InvalidCollider", "collision.isTrigger", "Breakable objects need a solid hit collider.");

            IReadOnlyList<PlaceableDrop> drops = _registered == null ? (IReadOnlyList<PlaceableDrop>)_drops : _registered.Drops;
            if (!health.HasValue && (drops.Count != 0 || (_registered == null ? _onDestroyed : _registered.OnDestroyed) != null))
                yield return ("MissingDurability", "durability", "Configure durability to use destruction drops or effects.");
            for (int i = 0; i < drops.Count; i++)
            {
                var drop = drops[i];
                if (!ContentRegistrationResult.IsValidId(drop.Id))
                    yield return ("InvalidReference", $"drops[{i}].id", "Provide a valid item ID.");
                if (drop.Count <= 0)
                    yield return ("InvalidDropCount", $"drops[{i}].count", "Drop count must be positive.");
                if (!IsFraction(drop.Condition))
                    yield return ("InvalidDropCondition", $"drops[{i}].condition", "Condition must be between 0 and 1.");
                if (!IsFraction(drop.Chance))
                    yield return ("InvalidDropChance", $"drops[{i}].chance", "Chance must be between 0 and 1.");
            }

            IReadOnlyList<Type> components = _registered == null ? (IReadOnlyList<Type>)_components : _registered.Components;
            for (int i = 0; i < components.Count; i++)
                if (components[i].IsAbstract || components[i].ContainsGenericParameters ||
                    components[i] == typeof(PlacedWorldObject) || typeof(BuildingEntity).IsAssignableFrom(components[i]) ||
                    typeof(UsableObject).IsAssignableFrom(components[i]) || components.Take(i).Contains(components[i]))
                    yield return ("InvalidComponent", $"components[{i}]", "Use a concrete, unique component that SLA does not manage.");

            var interaction = _registered == null ? _interaction : _registered.Interaction;
            if (interaction != null)
            {
                if (string.IsNullOrWhiteSpace(interaction.Prompt))
                    yield return ("InvalidInteraction", "interaction.prompt", "Provide an interaction prompt.");
                if (!IsPositive(interaction.Reach))
                    yield return ("InvalidInteraction", "interaction.reach", "Interaction reach must be finite and positive.");
                if ((_registered == null ? _onToggled : _registered.OnToggled) != null)
                    yield return ("ConflictingInteraction", "interaction", "Choose either a toggle or a general use effect.");
            }

            var trap = _registered == null ? _trap : _registered.Trap;
            foreach (var issue in ValidateBuilding(surfaces, health.HasValue, trap != null ||
                (_registered == null ? _contact : _registered.Contact) != null,
                (_registered == null ? _onToggled : _registered.OnToggled) != null))
                yield return issue;
            if (trap == null) yield break;
            const PlaceableTrapTrigger triggers = PlaceableTrapTrigger.Manual | PlaceableTrapTrigger.Contact | PlaceableTrapTrigger.Use;
            if (trap.Triggers == 0 || (trap.Triggers & ~triggers) != 0)
                yield return ("InvalidTrigger", "trap.triggers", "Choose at least one supported trigger.");
            if (!IsNonnegative(trap.Delay))
                yield return ("InvalidDelay", "trap.delay", "The delay must be finite and nonnegative.");
            if (!IsNonnegative(trap.Recovery) || (!trap.Rearm && trap.Recovery != 0f))
                yield return ("InvalidRecovery", "trap.recovery", "Configure a finite, nonnegative recovery time for a reusable trap.");
            if (trap.Elapsed == null)
                yield return ("MissingEffect", "trap.onElapsed", "Provide an effect to run when the delay expires.");
            if (trap.HasInteraction && string.IsNullOrWhiteSpace(trap.Prompt))
                yield return ("InvalidInteraction", "trap.prompt", "Provide an interaction prompt.");
            if (trap.HasInteraction && !IsPositive(trap.Reach))
                yield return ("InvalidInteraction", "trap.reach", "Interaction reach must be finite and positive.");
            if (!trap.Allows(PlaceableTrapTrigger.Contact) && trap.ContactFilter != null)
                yield return ("ConflictingTrigger", "trap.contactFilter", "Enable contact triggers to use a contact filter.");
            if (!ReferenceEquals(trap.ArmedSprite, null) && trap.ArmedSprite == null)
                yield return ("UnavailableResource", "trap.armedSprite", "The assigned armed sprite is no longer available.");
            if (!ReferenceEquals(trap.RecoverySprite, null) && trap.RecoverySprite == null)
                yield return ("UnavailableResource", "trap.recoverySprite", "The assigned recovery sprite is no longer available.");
            if ((_registered == null ? _contact : _registered.Contact) != null || interaction != null ||
                (_registered == null ? _onToggled : _registered.OnToggled) != null)
                yield return ("ConflictingTrigger", "trap", "Use the timed trap's own trigger configuration.");
        }

        private static bool IsPositive(float value) => PlaceableRuntime.IsFinite(value) && value > 0f;
        private static bool IsNonnegative(float value) => PlaceableRuntime.IsFinite(value) && value >= 0f;
        private static bool IsFraction(float value) => value >= 0f && value <= 1f;

    }

    /// <summary>A registered definition. Place it from the world authority after terrain is ready.</summary>
    public sealed class PlaceableObjectDefinition
    {
        internal PlaceableObjectDefinition(string id, string name, Sprite sprite, Sprite activeSprite, Vector2 sensor,
            float cooldown, Func<Limb, bool> contact, Sprite onSprite, Action<PlacedWorldObject, Body, bool> onToggled,
            PlaceableSurface surfaces, PlaceableCollision collision, float? maxHealth, PlaceableDrop[] drops,
            Type[] components, PlaceableInteraction interaction, Action<PlacedWorldObject> onDestroyed, PlaceableTrap trap,
            PlaceableBuildingOptions building)
        {
            Id = id;
            Name = name;
            Sprite = sprite;
            ActiveSprite = activeSprite;
            Sensor = sensor;
            Cooldown = cooldown;
            Contact = contact;
            OnSprite = onSprite;
            OnToggled = onToggled;
            Surfaces = surfaces;
            Collision = collision;
            MaxHealth = maxHealth;
            Drops = drops;
            Components = components;
            Interaction = interaction;
            OnDestroyed = onDestroyed;
            Trap = trap;
            Building = building;
        }

        public string Id { get; }
        public string Name { get; internal set; }
        public PlaceableSurface Surfaces { get; private set; }
        public float? MaxHealth { get; private set; }
        internal Sprite Sprite { get; private set; }
        internal Sprite ActiveSprite { get; }
        internal Vector2 Sensor { get; }
        internal float Cooldown { get; set; }
        internal Func<Limb, bool> Contact { get; }
        internal Sprite OnSprite { get; private set; }
        internal Action<PlacedWorldObject, Body, bool> OnToggled { get; private set; }
        internal PlaceableCollision Collision { get; private set; }
        internal PlaceableDrop[] Drops { get; private set; }
        internal Type[] Components { get; }
        internal PlaceableInteraction Interaction { get; private set; }
        internal Action<PlacedWorldObject> OnDestroyed { get; private set; }
        internal PlaceableTrap Trap { get; }
        internal PlaceableBuildingOptions Building { get; private set; }
        internal bool CanMove => Building?.Rigidbody is BuildingRigidbody body && body.Type != RigidbodyType2D.Static;

        internal bool CanReload => Trap == null && Contact == null && Components.Length == 0 &&
            Building?.Rigidbody == null && Building?.Animation == null && Building?.TriggerAnimation == null &&
            (Building == null || !Building.Sounds().Any());

        internal PlaceableObjectDefinition CopyForReload() => (PlaceableObjectDefinition)MemberwiseClone();

        internal void ApplyBasicDefinition(PlaceableObjectDefinition value)
        {
            Name = value.Name;
            Sprite = value.Sprite;
            Surfaces = value.Surfaces;
            MaxHealth = value.MaxHealth;
            OnSprite = value.OnSprite;
            OnToggled = value.OnToggled;
            Collision = value.Collision;
            Drops = value.Drops;
            Interaction = value.Interaction;
            OnDestroyed = value.OnDestroyed;
            Building = value.Building;
        }

        /// <summary>Resolves a registered definition by its owner-qualified ID.</summary>
        public static bool TryGetDefinition(string qualifiedId, out PlaceableObjectDefinition definition)
        {
            definition = null;
            return qualifiedId != null && PlaceableRuntime.TryGetDefinition(qualifiedId, out definition);
        }

        /// <summary>Seats one object on the first floor below the supplied world point.</summary>
        public bool TryPlace(Vector2 origin, out PlacedWorldObject instance, out string error) =>
            TryPlace(origin, PlaceableSurface.Floor, out instance, out error);

        /// <summary>Searches from the supplied point toward the support for one allowed face.</summary>
        public bool TryPlace(Vector2 origin, PlaceableSurface surface, out PlacedWorldObject instance, out string error) =>
            PlaceableRuntime.TryPlace(this, origin, surface, out instance, out error);

        /// <summary>Seats the object at the first terrain hit of a world-space ray. The surface normal chooses the mounting face.</summary>
        public bool TryPlaceAlongRay(Vector2 origin, Vector2 direction, float range, out PlacedWorldObject instance, out string error) =>
            PlaceableRuntime.TryPlaceAlongRay(this, origin, direction, range, out instance, out error);

        /// <summary>Places at an exact position and angle without requiring a supporting block.</summary>
        public bool TrySpawnAt(Vector2 position, float degrees, PlaceableSurface surface, out PlacedWorldObject instance, out string error) =>
            PlaceableRuntime.TrySpawnAt(this, position, degrees, surface, out instance, out error);

        /// <summary>Finds the live instance for this definition by its persistent identifier.</summary>
        public bool TryGetInstance(string instanceId, out PlacedWorldObject instance) =>
            PlaceableRuntime.TryGet(this, instanceId, out instance);
    }

    internal sealed class PlaceableCollision
    {
        internal readonly Vector2 Size;
        internal readonly Vector2 Offset;
        internal readonly bool IsTrigger;

        internal PlaceableCollision(Vector2 size, Vector2 offset, bool isTrigger)
        {
            Size = size;
            Offset = offset;
            IsTrigger = isTrigger;
        }
    }

    internal sealed class PlaceableDrop
    {
        internal readonly string Id;
        internal readonly int Count;
        internal readonly float Condition;
        internal readonly float Chance;

        internal PlaceableDrop(string id, int count, float condition, float chance)
        {
            Id = id;
            Count = count;
            Condition = condition;
            Chance = chance;
        }
    }

    internal sealed class PlaceableInteraction
    {
        internal readonly Action<PlacedWorldObject, Body> Effect;
        internal string Prompt { get; set; }
        internal readonly float Reach;

        internal PlaceableInteraction(Action<PlacedWorldObject, Body> effect, string prompt, float reach)
        {
            Effect = effect;
            Prompt = prompt;
            Reach = reach;
        }
    }
}
