using System;
using System.Collections.Generic;
using ScavLib.assets;
using ScavLib.util;
using UnityEngine;

namespace ScavLib.world
{
    /// <summary>A placed instance with authoritative contact, interaction and durability state.</summary>
    public sealed partial class PlacedWorldObject : MonoBehaviour
    {
        private const float DefaultReach = 3f;
        private readonly List<Collider2D> _contacts = new List<Collider2D>();
        private HashSet<Body> _occupants = new HashSet<Body>();
        private HashSet<Body> _current = new HashSet<Body>();
        private SpriteRenderer _renderer;
        private BuildingEntity _building;
        private bool _retired;
        private bool _runningEffect;
        [SerializeField] private string _prefabId;

        public string InstanceId { get; private set; }
        public PlaceableObjectDefinition Definition { get; private set; }
        public Vector2Int Anchor { get; private set; }
        public PlaceableSurface Surface { get; private set; }
        public Vector2 SurfaceNormal => PlaceableRuntime.Normal(Surface);
        public float? Health { get; private set; }
        public int ActivationCount { get; private set; }
        public float RemainingSeconds { get; private set; }
        public bool IsActive => RemainingSeconds > 0f;
        /// <summary>Whether this object's persistent switch is on.</summary>
        public bool IsOn => Definition?.OnToggled != null && (InteractionCount & 1) != 0;
        internal int InteractionCount { get; private set; }
        internal MountPlacement InitialPlacement { get; set; }
        internal UsableObject Usable { get; private set; }
        internal string UsePrompt => Definition.Trap != null
            ? (_trapPhase == PlaceableTrapPhase.Armed ? "Disarm" : Definition.Trap.Prompt)
            : Definition.Interaction?.Prompt ?? (IsOn ? "On" : "Off");

        /// <summary>Removes the object on the authority and from future saves and snapshots.</summary>
        public bool Remove() => PlaceableRuntime.Remove(this);

        /// <summary>Applies positive damage on the authority. Destruction effects run once when health reaches zero.</summary>
        public bool TryDamage(float amount)
        {
            if (!PlaceableRuntime.IsFinite(amount) || amount <= 0f || !Health.HasValue) return false;
            return SetHealthFromGame(Health.Value - amount);
        }

        /// <summary>Sets health on the world authority. Zero runs the normal destruction action.</summary>
        public bool TrySetHealth(float health) => health >= 0f && SetHealthFromGame(health);

        /// <summary>Uses the object as the local player. In Together, a client returns true once it has sent the request.</summary>
        public bool TryUse()
        {
            var camera = PlayerCamera.main;
            return camera != null && PlaceableRuntime.TryUse(this, camera.body);
        }

        internal void PreparePrefab(PlaceableObjectDefinition definition)
        {
            _prefabId = definition.Id;
            ConfigureComponents(definition, default);
        }

        private void OnEnable()
        {
            if (Definition != null || string.IsNullOrEmpty(_prefabId)) return;
            if (!PlaceableRuntime.TryGetDefinition(_prefabId, out var definition))
            {
                Retire();
                return;
            }
            if (WorldBuildings.IsTemplate(definition, gameObject))
            {
                gameObject.SetActive(false);
                return;
            }
            if (PlaceableRuntime.TryAttachPrefab(definition, this, out string error)) return;
            ScavLibPlugin.Log.LogWarning($"[ScavLib] Could not activate building '{_prefabId}': {error}");
            if (!_retired) Retire();
        }

        internal void Initialize(PlaceableObjectDefinition definition, string id, Vector2Int anchor, PlaceableSurface surface,
            int count, float left, int interactions, float? health, PlaceableTrapPhase? trapPhase)
        {
            Definition = definition;
            InstanceId = id;
            Anchor = anchor;
            Surface = surface;
            ConfigureComponents(definition, anchor);
            InitializeBuildingPhysics();
            RestoreState(count, left, interactions, health, trapPhase);
        }

        private void ConfigureComponents(PlaceableObjectDefinition definition, Vector2Int anchor)
        {
            _renderer = gameObject.GetComponent<SpriteRenderer>() ?? gameObject.AddComponent<SpriteRenderer>();
            _renderer.sprite = definition.Sprite;
            _renderer.sortingOrder = 4;
            if (definition.OnToggled != null || definition.Interaction != null || definition.Trap?.HasInteraction == true)
            {
                Usable = gameObject.GetComponent<UsableObject>() ?? gameObject.AddComponent<UsableObject>();
                Usable.didLangString = true;
            }
            if (definition.Collision != null || definition.MaxHealth.HasValue || definition.Building?.Rigidbody != null)
            {
                var box = gameObject.GetComponent<BoxCollider2D>() ?? gameObject.AddComponent<BoxCollider2D>();
                var collision = definition.Collision;
                box.size = collision?.Size ?? (Vector2)definition.Sprite.bounds.size;
                box.offset = collision?.Offset ?? (Vector2)definition.Sprite.bounds.center;
                box.isTrigger = collision?.IsTrigger == true;
                gameObject.layer = box.isTrigger ? 0 : LayerMask.NameToLayer("Ground");
            }
            if (definition.MaxHealth.HasValue && PlaceableNativeDamage.Available)
            {
                _building = gameObject.GetComponent<BuildingEntity>() ?? gameObject.AddComponent<BuildingEntity>();
                _building.id = definition.Id;
                _building.fullName = definition.Name;
                _building.requireGround = false;
                _building.blockPlacedOn = anchor;
                PlaceableNativeDamage.RawHealth(_building) = definition.MaxHealth.Value;
            }
        }

        internal void RestoreState(int count, float left, int interactions, float? health, PlaceableTrapPhase? trapPhase)
        {
            ActivationCount = count;
            RemainingSeconds = left;
            if (Definition.Trap is PlaceableTrap trap)
            {
                _trapPhase = trapPhase.GetValueOrDefault();
                float duration = _trapPhase == PlaceableTrapPhase.Armed ? trap.Delay :
                    _trapPhase == PlaceableTrapPhase.Recovering ? trap.Recovery : 0f;
                RemainingSeconds = Mathf.Min(left, duration);
            }
            InteractionCount = Usable == null ? 0 : interactions;
            if (Definition.MaxHealth.HasValue)
                SetHealth(Mathf.Min(health ?? Definition.MaxHealth.Value, Definition.MaxHealth.Value));
            UpdateSprite();
        }

        internal void RefreshBasicDefinition(float? health)
        {
            if (!this || _retired) return;
            if (_building != null) _building.fullName = Definition.Name;
            if (Definition.MaxHealth.HasValue) SetHealth(Mathf.Min(health ?? Definition.MaxHealth.Value, Definition.MaxHealth.Value));
            if (TryGetComponent<BoxCollider2D>(out var box))
            {
                var collision = Definition.Collision;
                box.size = collision?.Size ?? (Vector2)Definition.Sprite.bounds.size;
                box.offset = collision?.Offset ?? (Vector2)Definition.Sprite.bounds.center;
                box.isTrigger = collision?.IsTrigger == true;
                gameObject.layer = box.isTrigger ? 0 : LayerMask.NameToLayer("Ground");
            }
            UpdateSprite();
        }

        internal bool CanUse(Body player)
        {
            if (_retired || _runningEffect || Usable == null || player == null || !player.alive || !player.conscious) return false;
            if (Definition.Trap != null && (_changingTrap || (Health.HasValue && Health.Value <= 0f) || !CanUseTrap())) return false;
            float reach = Definition.Trap?.Reach ?? Definition.Interaction?.Reach ?? DefaultReach;
            return ((Vector2)(player.transform.position - transform.position)).sqrMagnitude <= reach * reach;
        }

        internal bool Covers(Vector2 point)
        {
            var bounds = _renderer.bounds;
            return point.x >= bounds.min.x && point.x <= bounds.max.x && point.y >= bounds.min.y && point.y <= bounds.max.y;
        }

        internal bool ApplyUse(Body player, int expectedCount)
        {
            if (InteractionCount != expectedCount || InteractionCount == int.MaxValue || !CanUse(player) ||
                !HasRequiredSupport())
                return false;

            InteractionCount++;
            if (Definition.Trap != null)
                return _trapPhase == PlaceableTrapPhase.Armed ? DisarmTrap() : ArmTrap(PlaceableTrapTrigger.Use, player);
            UpdateSprite();
            PlaceableRuntime.Changed();
            _runningEffect = true;
            try
            {
                Definition.OnToggled?.Invoke(this, player, IsOn);
                Definition.Interaction?.Effect(this, player);
            }
            catch (Exception ex) { ScavLibPlugin.Log.LogError($"Interaction effect '{Definition.Id}' failed: {ex}"); }
            finally { _runningEffect = false; }
            return true;
        }

        private bool SetHealthFromGame(float value)
        {
            if (_retired || Health.GetValueOrDefault() <= 0f || !PlaceableRuntime.IsReady ||
                !PlaceableRuntime.IsAuthority || !PlaceableRuntime.IsFinite(value) ||
                !HasRequiredSupport())
                return false;

            float next = Mathf.Clamp(value, 0f, Definition.MaxHealth.Value);
            if (next == Health.Value) return false;
            bool damaged = next < Health.Value;
            SetHealth(next);
            if (damaged) PlayBuildingHit();
            if (next > 0f)
            {
                PlaceableRuntime.Changed();
                return true;
            }

            try
            {
                Definition.OnDestroyed?.Invoke(this);
            }
            catch (Exception ex) { ScavLibPlugin.Log.LogError($"Destruction effect '{Definition.Id}' failed: {ex}"); }
            try
            {
                Vector2 position = (Vector2)transform.position + SurfaceNormal * 0.3f;
                foreach (var drop in Definition.Drops)
                {
                    if (drop.Chance == 0f || (drop.Chance < 1f && UnityEngine.Random.value >= drop.Chance)) continue;
                    for (int i = 0; i < drop.Count; i++)
                    {
                        var go = GameUtil.SpawnItem(drop.Id, position);
                        if (go != null && go.TryGetComponent<Item>(out var item)) item.SetCondition(drop.Condition);
                    }
                }
            }
            catch (Exception ex) { ScavLibPlugin.Log.LogError($"Destruction drops for '{Definition.Id}' failed: {ex}"); }
            finally { Remove(); }
            return true;
        }

        internal void SyncNativeHealth()
        {
            if (_building == null || !Health.HasValue) return;
            float raw = PlaceableNativeDamage.RawHealth(_building);
            if (raw != Health.Value && !SetHealthFromGame(raw)) SetHealth(Health.Value);
        }

        private void SetHealth(float value)
        {
            Health = value;
            if (_building != null) PlaceableNativeDamage.RawHealth(_building) = value;
        }

        internal void Retire()
        {
            _retired = true;
            gameObject.SetActive(false);
            Destroy(gameObject);
        }

        private void UpdateSprite()
        {
            Sprite phaseSprite = null;
            if (Definition.Trap is PlaceableTrap trap)
                phaseSprite = _trapPhase == PlaceableTrapPhase.Armed ? trap.ArmedSprite :
                    _trapPhase == PlaceableTrapPhase.Recovering ? trap.RecoverySprite : null;
            if (phaseSprite == null && ShowBuildingAnimation()) return;
            _animationPlayer?.Stop(restoreOriginal: false);
            if (Definition.Trap != null) _renderer.sprite = phaseSprite != null ? phaseSprite : Definition.Sprite;
            else if (IsOn && Definition.OnSprite != null) _renderer.sprite = Definition.OnSprite;
            else _renderer.sprite = IsActive && Definition.ActiveSprite != null ? Definition.ActiveSprite : Definition.Sprite;
        }

        private void FixedUpdate()
        {
            if (_retired || Definition == null || !PlaceableRuntime.IsReady) return;
            bool authority = PlaceableRuntime.IsAuthority;
            if (authority && !HasRequiredSupport()) { Remove(); return; }
            if (authority) UpdateBuildingPhysics();
            var trap = Definition.Trap;
            if (trap != null) AdvanceTrap();
            else if (IsActive)
            {
                RemainingSeconds = Mathf.Max(0f, RemainingSeconds - Time.fixedDeltaTime);
                if (!IsActive)
                {
                    UpdateSprite();
                    if (authority) PlaceableRuntime.Changed();
                }
            }

            if (!authority || _retired || (Definition.Contact == null && trap?.Allows(PlaceableTrapTrigger.Contact) != true)) return;

            Vector2 ground = PlaceableRuntime.SurfacePoint(Anchor, Surface);
            var filter = new ContactFilter2D { useTriggers = false };
            Physics2D.OverlapBox(ground + SurfaceNormal * (Definition.Sensor.y * 0.5f), Definition.Sensor,
                transform.eulerAngles.z, filter, _contacts);
            _current.Clear();
            foreach (var collider in _contacts)
            {
                if (_retired) break;
                var limb = Body.LimbFromObject(collider.gameObject, ground);
                var body = limb == null ? null : limb.body;
                if (body == null || !body.alive || !_current.Add(body) || _occupants.Contains(body))
                    continue;

                // Each body enters once even when several limb colliders cross the sensor.
                try
                {
                    if (trap != null)
                    {
                        if (_trapPhase == PlaceableTrapPhase.Ready &&
                            (trap.ContactFilter == null || trap.ContactFilter(limb)) && CanChangeTrap())
                            ArmTrap(PlaceableTrapTrigger.Contact, body);
                        continue;
                    }
                    if (IsActive) continue;
                    if (!Definition.Contact(limb) || _retired) continue;
                    ActivationCount++;
                    RemainingSeconds = Definition.Cooldown;
                    UpdateSprite();
                    PlaceableRuntime.Changed();
                    if (Definition.Building?.TriggerSound is ModAsset<AudioClip> sound)
                        WorldAudio.Play(sound, transform.position);
                    SpriteAnimationEffects.Trigger(Definition.Building?.TriggerAnimation, _renderer);
                }
                catch (Exception ex) { ScavLibPlugin.Log.LogError($"Contact effect '{Definition.Id}' failed: {ex}"); }
            }
            var previous = _occupants;
            _occupants = _current;
            _current = previous;
        }

        private void OnDestroy()
        {
            if (!_retired) PlaceableRuntime.Forget(this);
        }
    }
}
