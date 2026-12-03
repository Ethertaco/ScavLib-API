using System;
using ScavLib.assets;
using ScavLib.compat.ccl;
using ScavLib.content;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using ScavLib.liquid;
using ScavLib.save;

namespace ScavLib.item
{

    /// <summary>Builds custom items from game templates and registers them for spawning.</summary>
    public class CustomItemBuilder
    {
        // Builders that called Register() before Item.SetupItems ran are parked
        // here; ItemSetupItemsPatch.Postfix calls FlushPending() to drain it.
        private static readonly List<CustomItemBuilder> _pending
            = new List<CustomItemBuilder>();
        /// <summary>The outcome of the most recent registration request.</summary>
        public ContentRegistrationResult RegistrationResult { get; private set; }

        /// <summary>The outcome of the most recent registration request.</summary>
        public ItemRegistrationStatus RegistrationStatus => (ItemRegistrationStatus)RegistrationResult.Status;

        /// <summary>The registration failure, when the current status is Failed.</summary>
        public string RegistrationError => RegistrationResult.Error;

        private readonly string _id;
        private readonly string _owner;
        private string _templateId;
        private Sprite _sprite;
        private Sprite _liquidFillSprite;

        private Dictionary<string, object> _overrides
            = new Dictionary<string, object>();

        private List<Action<GameObject>> _onSpawnHooks
            = new List<Action<GameObject>>();
        private List<Type> _spawnComponents = new List<Type>();
        private Action<GameObject> _userOnSpawn;
        private ItemContainerSettings _containerSettings;
        private AdvancedItemSettings _advanced;
        private NativeItemArt _art;

        private ItemInfo.Use _pendingUseActionAppend;
        private ItemInfo.UseLimb _pendingUseLimbActionAppend;
        private ItemUseEffect[] _useEffects, _limbUseEffects;

        private Dictionary<string, string> _names = new Dictionary<string, string>();
        private Dictionary<string, string> _descs = new Dictionary<string, string>();
        private Dictionary<string, string> _instanceDefaults = new Dictionary<string, string>(StringComparer.Ordinal);
        private bool? _metamorphicDrop;

        private const string DefaultLang = "EN";

        private CustomItemBuilder(string id, string owner, ItemTemplate template)
        {
            _id = id;
            _owner = owner;
            _templateId = template.ToResourceId();
        }

        private CustomItemBuilder(string id, string owner, string templateResourceId)
        {
            _id = id;
            _owner = owner;
            _templateId = templateResourceId;
        }

        public static CustomItemBuilder Create(string id, string owner, ItemTemplate template)
            => new CustomItemBuilder(id, owner, template);

        public static CustomItemBuilder Create(string id, string owner, string templateResourceId)
            => new CustomItemBuilder(id, owner, templateResourceId);

        public static CustomItemBuilder Pistol(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.Pistol);
        public static CustomItemBuilder Rifle(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.Rifle);
        public static CustomItemBuilder Shotgun(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.Shotgun);
        public static CustomItemBuilder Magazine(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.SmallMagazine);
        public static CustomItemBuilder SmallBattery(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.SmallBattery);
        public static CustomItemBuilder MediumBattery(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.MediumBattery);
        public static CustomItemBuilder LargeBattery(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.LargeBattery);
        public static CustomItemBuilder Canteen(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.Canteen);
        public static CustomItemBuilder Flashlight(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.Flashlight);
        public static CustomItemBuilder Backpack(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.SmallPack);
        public static CustomItemBuilder Explosive(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.Explosive);

        public static CustomItemBuilder Helmet(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.Helmet);
        public static CustomItemBuilder BikeHelmet(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.BikeHelmet);
        public static CustomItemBuilder RiotHelmet(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.RiotHelmet);
        public static CustomItemBuilder Hoodie(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.Hoodie);
        public static CustomItemBuilder Shirt(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.Shirt);
        public static CustomItemBuilder TorsoArmor(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.TorsoArmor);
        public static CustomItemBuilder BellyArmor(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.BellyArmor);
        public static CustomItemBuilder Belt(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.Belt);
        public static CustomItemBuilder Bandolier(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.Bandolier);
        public static CustomItemBuilder FannyPack(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.FannyPack);
        public static CustomItemBuilder LegPouch(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.LegPouch);
        public static CustomItemBuilder MaterialPouch(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.MaterialPouch);
        public static CustomItemBuilder KneePads(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.KneePads);
        public static CustomItemBuilder Sneakers(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.Sneakers);
        public static CustomItemBuilder Boots(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.Boots);
        public static CustomItemBuilder Gloves(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.Gloves);
        public static CustomItemBuilder TacticalGloves(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.TacticalGloves);
        public static CustomItemBuilder ArmWarmers(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.ArmWarmers);
        public static CustomItemBuilder LimbWraps(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.LimbWraps);
        public static CustomItemBuilder DustMask(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.DustMask);
        public static CustomItemBuilder Goggles(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.Goggles);
        public static CustomItemBuilder Balaclava(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.Balaclava);
        public static CustomItemBuilder Scarf(string id, string owner) => new CustomItemBuilder(id, owner, ItemTemplate.Scarf);

        public static CustomItemBuilder Wearable(string id, string owner,
            ItemTemplate template, VanillaLimb limb, VanillaWearSlot slot)
        {
            var b = new CustomItemBuilder(id, owner, template);
            b._overrides[nameof(ItemInfo.wearable)] = true;
            b._overrides[nameof(ItemInfo.desiredWearLimb)] = limb.ToName();
            b._overrides[nameof(ItemInfo.wearSlotId)] = slot.ToSlotId();
            return b;
        }

        public CustomItemBuilder Template(ItemTemplate template) { _templateId = template.ToResourceId(); return this; }
        public CustomItemBuilder Template(string resourceId) { _templateId = resourceId; return this; }

        public CustomItemBuilder Sprite(Sprite sprite) { _sprite = sprite; return this; }
        public CustomItemBuilder LiquidFillSprite(Sprite fill) { _liquidFillSprite = fill; return this; }

        /// <summary>Declares a typed default for an item instance. Each read returns its own value.</summary>
        public CustomItemBuilder WithDefaultData<T>(string key, T value)
        {
            _instanceDefaults[ItemSaveData.TypedKey(_owner, key)] = ItemSaveData.Encode(value);
            return this;
        }

        /// <summary>Overrides eligibility for a metamorphic crystal drop.</summary>
        public CustomItemBuilder MetamorphicDrop(bool include = true) { _metamorphicDrop = include; return this; }

        private NativeItemArt ArtOptions => _art ??= new NativeItemArt();

        /// <summary>Animates the native inventory icon while the item occupies a slot.</summary>
        public CustomItemBuilder IconAnimation(SpriteAnimation clip)
        { ArtOptions.Icon = clip ?? throw new ArgumentNullException(nameof(clip)); return this; }

        /// <summary>Animates this item's renderer on the ground and when held.</summary>
        public CustomItemBuilder WorldAnimation(SpriteAnimation clip)
        { ArtOptions.World = clip ?? throw new ArgumentNullException(nameof(clip)); return this; }

        /// <summary>Sets the inventory icon size in UI units or scales its native fitted size.</summary>
        public CustomItemBuilder InventoryIconLayout(float scale = 1f, Vector2? size = null)
        { ArtOptions.IconScale = scale; ArtOptions.IconSize = size; return this; }

        /// <summary>Positions this item relative to its native hand slot.</summary>
        public CustomItemBuilder HeldOffset(Vector2 offset) { ArtOptions.HandOffset = offset; return this; }

        /// <summary>Changes the empty end of the native condition-to-weight curve.</summary>
        public CustomItemBuilder ConditionWeightFloor(float weight) { ArtOptions.WeightFloor = weight; return this; }

        /// <summary>Sets the sorting offset for secondary wearable parts relative to their limbs.</summary>
        public CustomItemBuilder WornPartSortOffset(int offset) { ArtOptions.SecondarySortOffset = offset; return this; }

        /// <summary>Sets absolute renderer orders for the worn item and its secondary limb sprites.</summary>
        public CustomItemBuilder WornSortingOrder(int? primary, int? secondary)
        {
            ArtOptions.PrimarySortOrder = primary;
            ArtOptions.SecondarySortOrder = secondary;
            return this;
        }

        /// <summary>Animates the main worn sprite while the item is attached to its wear limb.</summary>
        public CustomItemBuilder WornAnimation(SpriteAnimation clip)
        { ArtOptions.Worn = clip ?? throw new ArgumentNullException(nameof(clip)); return this; }

        /// <summary>Animates the native liquid fill sprite in the world and in the inventory.</summary>
        public CustomItemBuilder LiquidMaskAnimation(SpriteAnimation clip)
        { ArtOptions.LiquidMask = clip ?? throw new ArgumentNullException(nameof(clip)); return this; }

        private CustomItemBuilder Set(string field, object value)
        {
            _overrides[field] = value;
            return this;
        }

        public CustomItemBuilder Category(string category) => Set(nameof(ItemInfo.category), category);
        public CustomItemBuilder Weight(float w) => Set(nameof(ItemInfo.weight), w);
        public CustomItemBuilder Value(int v) => Set(nameof(ItemInfo.value), v);
        public CustomItemBuilder SlotRotation(float r) => Set(nameof(ItemInfo.slotRotation), r);
        public CustomItemBuilder Combineable(bool b = true) => Set(nameof(ItemInfo.combineable), b);
        public CustomItemBuilder DestroyAtZeroCondition(bool b = true) => Set(nameof(ItemInfo.destroyAtZeroCondition), b);
        public CustomItemBuilder ScaleWeightWithCondition(bool b = true) => Set(nameof(ItemInfo.scaleWeightWithCondition), b);
        public CustomItemBuilder DecayMinutes(float m) => Set(nameof(ItemInfo.decayMinutes), m);
        public CustomItemBuilder DecayInfo(ItemInfo.DecayType flags) => Set(nameof(ItemInfo.decayInfo), (byte)flags);
        public CustomItemBuilder DecayInfo(byte flags) => Set(nameof(ItemInfo.decayInfo), flags);
        public CustomItemBuilder RotSpeed(float speed) => Set(nameof(ItemInfo.rotSpeed), speed);
        public CustomItemBuilder OnlyHoldInHands(bool b = true) => Set(nameof(ItemInfo.onlyHoldInHands), b);
        public CustomItemBuilder AutoAttack(bool b = true) => Set(nameof(ItemInfo.autoAttack), b);
        public CustomItemBuilder UsableWithLMB(bool b = true) => Set(nameof(ItemInfo.usableWithLMB), b);

        /// <summary>Replaces the normal use action with data that a room client can apply.</summary>
        public CustomItemBuilder WithUseEffects(params ItemUseEffect[] effects)
        {
            _useEffects = ItemUseEffect.Validate(effects, limb: false);
            return this;
        }

        /// <summary>Replaces the treatment action with data that a room client can apply.</summary>
        public CustomItemBuilder WithLimbUseEffects(params ItemUseEffect[] effects)
        {
            _limbUseEffects = ItemUseEffect.Validate(effects, limb: true);
            return this;
        }
        public CustomItemBuilder IgnoreDepression(bool b = true) => Set(nameof(ItemInfo.ignoreDepression), b);
        public CustomItemBuilder Tags(params string[] tags) => Set(nameof(ItemInfo.tags), tags == null ? "" : string.Join(",", tags));
        public CustomItemBuilder Recognition(int level) => Set(nameof(ItemInfo.rec), new Recognition(level));

        public CustomItemBuilder Quality(string id, float amount = 1f)
        {

            List<CraftingQuality> list;
            if (_overrides.TryGetValue(nameof(ItemInfo.qualities), out var existing)
                && existing is List<CraftingQuality> el)
            {
                list = el;
            }
            else
            {
                list = new List<CraftingQuality>();
                _overrides[nameof(ItemInfo.qualities)] = list;
            }
            list.Add(new CraftingQuality(id, amount));
            return this;
        }

        public CustomItemBuilder Usable(ItemInfo.Use action, bool replace = true)
        {
            _overrides[nameof(ItemInfo.usable)] = true;
            if (replace)
            {
                _overrides[nameof(ItemInfo.useAction)] = action;
            }
            else
            {

                _pendingUseActionAppend = action;
            }
            return this;
        }

        public CustomItemBuilder UsableOnLimb(ItemInfo.UseLimb action, bool replace = true)
        {
            _overrides[nameof(ItemInfo.usableOnLimb)] = true;
            if (replace)
            {
                _overrides[nameof(ItemInfo.useLimbAction)] = action;
            }
            else
            {
                _pendingUseLimbActionAppend = action;
            }
            return this;
        }

        public CustomItemBuilder WearableArmor(float armor) => Set(nameof(ItemInfo.wearableArmor), armor);
        public CustomItemBuilder WearableIsolation(float iso) => Set(nameof(ItemInfo.wearableIsolation), iso);
        public CustomItemBuilder WearableHitDurabilityLossMultiplier(float m) => Set(nameof(ItemInfo.wearableHitDurabilityLossMultiplier), m);
        public CustomItemBuilder WearableVisualOffset(int offset) => Set(nameof(ItemInfo.wearableVisualOffset), offset);
        public CustomItemBuilder WearableCanBeHeld(bool b = true) => Set(nameof(ItemInfo.wearableCanBeHeld), b);
        public CustomItemBuilder JumpHeightMultChange(float change) => Set(nameof(ItemInfo.jumpHeightMultChange), change);

        public CustomItemBuilder WearSlot(VanillaLimb limb, VanillaWearSlot slot)
        {
            _overrides[nameof(ItemInfo.wearable)] = true;
            _overrides[nameof(ItemInfo.desiredWearLimb)] = limb.ToName();
            _overrides[nameof(ItemInfo.wearSlotId)] = slot.ToSlotId();
            return this;
        }

        public CustomItemBuilder Wearable(
            VanillaLimb desiredWearLimb,
            VanillaWearSlot wearSlotId,
            float armor = 0f,
            float isolation = 0f)
        {
            _overrides[nameof(ItemInfo.wearable)] = true;
            _overrides[nameof(ItemInfo.desiredWearLimb)] = desiredWearLimb.ToName();
            _overrides[nameof(ItemInfo.wearSlotId)] = wearSlotId.ToSlotId();
            if (armor != 0f) _overrides[nameof(ItemInfo.wearableArmor)] = armor;
            if (isolation != 0f) _overrides[nameof(ItemInfo.wearableIsolation)] = isolation;
            return this;
        }

        public CustomItemBuilder Capacity(float capacity) => Set(nameof(LiquidItemInfo.capacity), capacity);
        public CustomItemBuilder AutoFill(bool b = true) => Set(nameof(LiquidItemInfo.autoFill), b);

        public CustomItemBuilder DefaultContents(params (string liquidId, float amount)[] contents)
        {
            var list = new List<LiquidStack>();
            if (contents != null)
                foreach (var c in contents)
                    list.Add(new LiquidStack(c.liquidId, c.amount));
            _overrides[nameof(LiquidItemInfo.defaultContents)] = list;
            return this;
        }

        public CustomItemBuilder MaxCharge(float maxCharge) => Set(nameof(BatteryInfo.maxCharge), maxCharge);

        private AdvancedItemSettings AdvancedOptions => _advanced ??= new AdvancedItemSettings();
        private GunItemOptions GunOptions => AdvancedOptions.Gun ??= new GunItemOptions();

        public CustomItemBuilder DeviceBattery(DeviceBatteryOptions options)
        {
            AdvancedOptions.Battery = (options ?? throw new ArgumentNullException(nameof(options))).Snapshot();
            return this;
        }

        public CustomItemBuilder FlashlightLight(FlashlightLightOptions options)
        {
            AdvancedOptions.Light = (options ?? throw new ArgumentNullException(nameof(options))).Snapshot();
            AdvancedOptions.AttachItemLight = false;
            return this;
        }

        /// <summary>Adds a native LightItem that follows the item's container and enabled state.</summary>
        public CustomItemBuilder ItemLight(FlashlightLightOptions options)
        {
            AdvancedOptions.Light = (options ?? throw new ArgumentNullException(nameof(options))).Snapshot();
            AdvancedOptions.AttachItemLight = true;
            return this;
        }

        public CustomItemBuilder Gun(GunItemOptions options)
        {
            AdvancedOptions.Gun = (options ?? throw new ArgumentNullException(nameof(options))).Snapshot();
            return this;
        }

        public CustomItemBuilder AmmoType(GunScript.AmmoType ammoType)
        {
            AdvancedOptions.Caliber = ammoType;
            return this;
        }

        public CustomItemBuilder AmmoMaxRounds(int maxRounds)
        {
            AdvancedOptions.AmmoCapacity = maxRounds;
            return this;
        }

        /// <summary>Initial number of rounds in each newly spawned magazine. Reloaded items restore their saved count.</summary>
        public CustomItemBuilder AmmoStartingRounds(int rounds)
        {
            AdvancedOptions.StartingRounds = rounds;
            return this;
        }

        public CustomItemBuilder GunMagCapacity(int cap) { GunOptions.MagazineCapacity = cap; return this; }

        public CustomItemBuilder GunDamage(float structureDamage, float animalDamage)
        {
            GunOptions.StructureDamage = structureDamage;
            GunOptions.AnimalDamage = animalDamage;
            return this;
        }

        public CustomItemBuilder GunShotsPerFire(int shots) { GunOptions.ProjectilesPerShot = shots; return this; }
        public CustomItemBuilder GunVerticalSpread(float spread) { GunOptions.Spread = spread; return this; }

        public CustomItemBuilder GunSprites(Sprite normal, Sprite racked, Sprite normalNoMag, Sprite rackedNoMag)
        {
            GunOptions.ReadyWithMagazine = normal;
            GunOptions.RackedWithMagazine = racked;
            GunOptions.ReadyWithoutMagazine = normalNoMag;
            GunOptions.RackedWithoutMagazine = rackedNoMag;
            return this;
        }

        public CustomItemBuilder WornOffset(Vector2 offset) { AdvancedOptions.WornOffset = offset; return this; }

        /// <summary>Adds or replaces an extra sprite on the given limb when the item is worn.</summary>
        public CustomItemBuilder WornPart(VanillaLimb limb, Sprite sprite, Vector2 offset = default)
        {
            AdvancedOptions.WornParts[limb] = (sprite, offset);
            return this;
        }

        /// <summary>Adds an animated secondary sprite to a limb while the item is worn.</summary>
        public CustomItemBuilder WornPartAnimation(VanillaLimb limb, SpriteAnimation clip, Vector2 offset = default)
        {
            ArtOptions.Parts[limb] = clip ?? throw new ArgumentNullException(nameof(clip));
            return WornPart(limb, clip.Frames[0].Sprite, offset);
        }

        public CustomItemBuilder Bandage(BandageItemOptions options)
        {
            AdvancedOptions.Bandage = (options ?? throw new ArgumentNullException(nameof(options))).Snapshot();
            return this;
        }

        /// <summary>Uses the original injection minigame. Use the container methods to set capacity and contents.</summary>
        public CustomItemBuilder Syringe(float millilitersPerFullUse, Color? minigameColor = null)
        {
            AdvancedOptions.Syringe = (millilitersPerFullUse, minigameColor);
            return this;
        }

        public CustomItemBuilder ToolAttack(ToolAttackOptions options)
        {
            AdvancedOptions.Tool = (options ?? throw new ArgumentNullException(nameof(options))).Snapshot();
            return this;
        }

        public CustomItemBuilder ContainerCapacity(float maxWeight, float maxWeightPerItem)
        {
            var settings = _containerSettings ??= new ItemContainerSettings();
            settings.Capacity = maxWeight;
            settings.MaxWeightPerItem = maxWeightPerItem;
            return this;
        }

        public CustomItemBuilder ContainerTagRestriction(params string[] tags)
        {
            (_containerSettings ??= new ItemContainerSettings()).TagRestriction =
                tags == null ? Array.Empty<string>() : (string[])tags.Clone();
            return this;
        }

        public CustomItemBuilder ContainerItemsVisible(bool visible = true)
        {
            (_containerSettings ??= new ItemContainerSettings()).ItemsVisible = visible;
            return this;
        }

        public CustomItemBuilder ContainerEncumberance(float multiplier)
        {
            (_containerSettings ??= new ItemContainerSettings()).EncumbranceMultiplier = multiplier;
            return this;
        }

        public CustomItemBuilder DisplayName(string en) { _names[DefaultLang] = en; return this; }
        public CustomItemBuilder DisplayName(IDictionary<string, string> byLang) { CopyInto(byLang, _names); return this; }
        public CustomItemBuilder Description(string en) { _descs[DefaultLang] = en; return this; }
        public CustomItemBuilder Description(IDictionary<string, string> byLang) { CopyInto(byLang, _descs); return this; }

        /// <summary>Runs a local callback once per spawned item, after its declared components are attached.</summary>
        /// <remarks>With CUCoreLib the callback runs on the item's first Start, after CUCoreLib applies its item definition.</remarks>
        public CustomItemBuilder OnSpawn(Action<GameObject> hook) { _userOnSpawn = hook; return this; }

        /// <summary>Attaches a component to each spawned item in either content backend.</summary>
        /// <remarks>Use a concrete, non-generic MonoBehaviour type. A component already on the prefab is reused.</remarks>
        public CustomItemBuilder WithComponent<T>() where T : MonoBehaviour
        {
            var component = typeof(T);
            if (component == typeof(MonoBehaviour) || component.IsAbstract || component.IsGenericType)
                throw new ArgumentException($"'{component.FullName}' must be a concrete, non-generic MonoBehaviour.");
            if (!_spawnComponents.Contains(component))
                _spawnComponents.Add(component);
            return this;
        }

        internal ContentPreflightDefinition SnapshotForPreflight()
        {
            _overrides.TryGetValue(nameof(LiquidItemInfo.defaultContents), out var contents);
            _overrides.TryGetValue(nameof(ItemInfo.qualities), out var qualities);
            return new ContentPreflightDefinition("item", _id, _owner)
            {
                TemplateId = _templateId,
                ItemFields = new Dictionary<string, object>(_overrides),
                Sprite = _sprite,
                LiquidFillSprite = _liquidFillSprite,
                ContainerSettings = _containerSettings != null,
                AdvancedItem = _advanced?.Snapshot(),
                ItemArt = _art?.Snapshot(),
                SpawnHook = _userOnSpawn != null || _onSpawnHooks.Count != 0,
                SpawnComponents = _spawnComponents.Count != 0,
                DefaultLiquids = (contents as List<LiquidStack>)?.Select(x => x.liquidId).ToArray() ?? Array.Empty<string>(),
                Qualities = (qualities as List<CraftingQuality>)?.Select(x => x.id).ToArray() ?? Array.Empty<string>()
            };
        }

        internal CustomItemBuilder CopyForBatch()
        {
            var copy = (CustomItemBuilder)MemberwiseClone();
            copy.RegistrationResult = default;
            copy._overrides = new Dictionary<string, object>(_overrides);
            if (_overrides.TryGetValue(nameof(ItemInfo.qualities), out var qualities) && qualities is List<CraftingQuality> list)
                copy._overrides[nameof(ItemInfo.qualities)] = list.Select(x => new CraftingQuality(x.id, x.amount)).ToList();
            if (_overrides.TryGetValue(nameof(LiquidItemInfo.defaultContents), out var contents) && contents is List<LiquidStack> stacks)
                copy._overrides[nameof(LiquidItemInfo.defaultContents)] = new List<LiquidStack>(stacks);
            copy._onSpawnHooks = new List<Action<GameObject>>(_onSpawnHooks);
            copy._spawnComponents = new List<Type>(_spawnComponents);
            copy._containerSettings = _containerSettings?.Snapshot();
            copy._advanced = _advanced?.Snapshot();
            copy._art = _art?.Snapshot();
            copy._names = new Dictionary<string, string>(_names);
            copy._descs = new Dictionary<string, string>(_descs);
            copy._instanceDefaults = new Dictionary<string, string>(_instanceDefaults, StringComparer.Ordinal);
            return copy;
        }

        public bool Register() => Register(out _);

        public bool Register(out string error)
        {
            if (ContentReloadTransaction.RegistrationBatch is ContentReloadBatch batch)
            {
                batch.Add(this);
                RegistrationResult = ContentRegistrationResult.Pending.ForContent("item", _id, batch.Owner);
                error = null;
                return true;
            }
            ContentReloadTransaction.RequirePublication();
            if (RegistrationResult.Status != ContentRegistrationStatus.Pending)
            {
                if (!ContentRegistrationResult.IsValidId(_id) || !ContentRegistrationResult.IsValidId(_templateId))
                    RegistrationResult = Failed("Item and template IDs must be non-empty and have no surrounding whitespace.",
                        !ContentRegistrationResult.IsValidId(_id) ? "id" : "template", "InvalidId");
                else if (string.IsNullOrWhiteSpace(_owner))
                    RegistrationResult = Failed(ContentRegistrationResult.MissingOwnerError, "owner", "MissingOwner");
                else if (CclContentBackend.UnavailableReason is string reason)
                    RegistrationResult = Failed(reason, "backend", "BackendUnavailable");
                else if (!CclContentBackend.Initialized || Item.GlobalItems == null)
                {
                    _pending.Add(this);
                    RegistrationResult = ContentRegistrationResult.Pending.ForContent("item", _id, _owner);
                }
                else
                    Publish();
            }
            error = RegistrationResult.Error;
            return RegistrationResult.Accepted;
        }

        private ContentRegistrationResult Failed(string reason, string path = "registration", string code = "RegistrationFailed") =>
            ContentRegistrationResult.Failed("item", _id, _owner, reason, path, code);

        private void Publish()
        {
            try
            {
                RegistrationResult = TryPublish(out var error, out var path, out var code) ?
                    ContentRegistrationResult.Registered.ForContent("item", _id, ContentRegistrationResult.ResolveOwner(_owner)) :
                    Failed(error, path, code);
            }
            catch (Exception ex)
            {
                RegistrationResult = Failed(ex.GetBaseException().Message);
            }
        }

        private bool TryPublish(out string error, out string path, out string code)
        {
            var vanilla = ResolveVanillaInfo(_templateId);
            if (vanilla == null)
            {
                error = $"Cannot resolve ItemInfo for template '{_templateId}'.";
                path = "template";
                code = "UnknownTemplate";
                return false;
            }

            ItemInfo cloned = CloneItemInfo(vanilla);
            ItemAdjustments.RestoreTemplateFields(vanilla, cloned);

            ApplyOverrides(cloned);

            var advanced = _advanced?.Snapshot();
            var art = _art?.Snapshot();
            if (art != null)
            {
                var prefab = PrefabTemplateCache.Resolve(_templateId) as GameObject;
                var issue = art.Validate(prefab, cloned.wearable).FirstOrDefault();
                if (issue.Message != null)
                {
                    error = issue.Message;
                    path = issue.Path;
                    code = "ItemAnimationField";
                    return false;
                }
            }
            if (advanced != null)
            {
                var prefab = PrefabTemplateCache.Resolve(_templateId) as GameObject;
                if (!prefab)
                {
                    error = $"Cannot resolve item prefab for template '{_templateId}'.";
                    path = "template";
                    code = "UnknownTemplate";
                    return false;
                }
                var issue = advanced.Validate(_templateId, prefab, cloned, cloned.wearable).FirstOrDefault();
                if (issue.Message != null)
                {
                    error = issue.Message;
                    path = issue.Path;
                    code = "AdvancedItemField";
                    return false;
                }
                if (patches.AdvancedItemPatches.UnavailableField(advanced) is string unavailable)
                {
                    error = $"The game patch required by '{unavailable}' did not load.";
                    path = unavailable;
                    code = "NativePatchUnavailable";
                    return false;
                }
                advanced.ConfigureActions(cloned);
            }

            ItemUseEffect.Install(cloned, ContentRegistrationResult.ResolveOwner(_owner), _useEffects, _limbUseEffects);
            if (_pendingUseActionAppend != null)
            {
                var vanillaUse = cloned.useAction;
                var append = _pendingUseActionAppend;
                cloned.useAction = (b, it) =>
                {
                    try { vanillaUse?.Invoke(b, it); }
                    catch (Exception ex)
                    {
                        ScavLibPlugin.Log.LogError(
                            $"[CustomItemBuilder] vanilla useAction on '{_id}' threw: {ex}");
                    }
                    try { append(b, it); }
                    catch (Exception ex)
                    {
                        ScavLibPlugin.Log.LogError(
                            $"[CustomItemBuilder] appended useAction on '{_id}' threw: {ex}");
                    }
                };
                cloned.usable = true;
            }

            if (_pendingUseLimbActionAppend != null)
            {
                var vanillaLimbUse = cloned.useLimbAction;
                var append = _pendingUseLimbActionAppend;
                cloned.useLimbAction = (l, it) =>
                {
                    try { vanillaLimbUse?.Invoke(l, it); }
                    catch (Exception ex)
                    {
                        ScavLibPlugin.Log.LogError(
                            $"[CustomItemBuilder] vanilla useLimbAction on '{_id}' threw: {ex}");
                    }
                    try { append(l, it); }
                    catch (Exception ex)
                    {
                        ScavLibPlugin.Log.LogError(
                            $"[CustomItemBuilder] appended useLimbAction on '{_id}' threw: {ex}");
                    }
                };
                cloned.usableOnLimb = true;
            }

            cloned.fullName = _names.TryGetValue(DefaultLang, out var en) ? en : _id;
            cloned.description = _descs.TryGetValue(DefaultLang, out var d) ? d : "";

            var containerSettings = _containerSettings?.Snapshot();
            Action<GameObject> composedOnSpawn = ComposeOnSpawn(CclContentBackend.Selected ? null : containerSettings);

            var item = new CustomItem(_id, ContentRegistrationResult.ResolveOwner(_owner), cloned, _sprite, _templateId,
                _liquidFillSprite ? _liquidFillSprite : art?.LiquidMask?.Frames[0].Sprite, composedOnSpawn,
                new Dictionary<string, string>(_names),
                new Dictionary<string, string>(_descs), containerSettings,
                _spawnComponents.ToArray(), advanced, art, new Dictionary<string, string>(_instanceDefaults, StringComparer.Ordinal), _metamorphicDrop,
                _useEffects, _limbUseEffects);

            return CustomItemRegistry.TryRegister(item, out error, out path, out code);
        }

        internal static bool HasPending => _pending.Count != 0;

        // Drain deferred builders after vanilla item setup.
        internal static void FlushPending()
        {
            if (!HasPending || Item.GlobalItems == null) return;
            var snapshot = _pending.ToArray();
            _pending.Clear();
            foreach (var b in snapshot)
                b.Publish();
        }

        private static ItemInfo ResolveVanillaInfo(string templateId)
        {
            if (string.IsNullOrEmpty(templateId)) return null;

            if (Item.GlobalItems != null
                && Item.GlobalItems.TryGetValue(templateId, out var fromReg)
                && fromReg != null)
                return fromReg;

            try
            {
                var prefab = Resources.Load<GameObject>(templateId);
                if (prefab == null) return null;
                var itemComp = prefab.GetComponent<Item>();
                if (itemComp == null) return null;
                var f = typeof(Item).GetField("info",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                return f?.GetValue(itemComp) as ItemInfo;
            }
            catch (Exception ex)
            {
                ScavLibPlugin.Log.LogWarning(
                    $"[CustomItemBuilder] Prefab-fallback for '{templateId}' threw: {ex.Message}");
                return null;
            }
        }

        internal static ItemInfo CloneItemInfo(ItemInfo src)
        {
            var type = src.GetType();

            ItemInfo dst;
            try
            {
                dst = (ItemInfo)Activator.CreateInstance(type);
            }
            catch (Exception ex)
            {
                ScavLibPlugin.Log.LogError(
                    $"[CustomItemBuilder] CreateInstance({type.Name}) failed: {ex.Message}. " +
                    $"Falling back to plain ItemInfo — subtype-specific fields will be lost.");
                dst = new ItemInfo();
            }

            foreach (var f in type.GetFields(BindingFlags.Instance | BindingFlags.Public))
            {
                try { f.SetValue(dst, CopyItemField(f.GetValue(src))); }
                catch { }
            }
            dst.SetTags();
            return dst;
        }

        internal static object CopyItemField(object value)
        {
            if (value is List<CraftingQuality> qualities)
                return qualities.Select(quality => quality == null ? null : new CraftingQuality(quality.id, quality.amount)).ToList();
            if (value is List<LiquidStack> liquids)
                return liquids.Select(liquid => liquid == null ? null : new LiquidStack(liquid.liquidId, liquid.amount)).ToList();
            if (value is Recognition recognition) return new Recognition(recognition.min);
            if (value is Array array) return array.Clone();
            return value;
        }

        private void ApplyOverrides(ItemInfo target)
        {
            var type = target.GetType();
            foreach (var kv in _overrides)
            {
                var field = type.GetField(kv.Key,
                    BindingFlags.Instance | BindingFlags.Public);

                if (field == null)
                {
                    ScavLibPlugin.Log.LogWarning(
                        $"[CustomItemBuilder] Override field '{kv.Key}' not found on " +
                        $"type '{type.Name}' for item '{_id}'. " +
                        $"(Did you call a Liquid-only setter on a non-liquid template, " +
                        $"or a Battery-only setter on a non-battery template?)");
                    continue;
                }

                try
                {
                    field.SetValue(target, kv.Value);
                }
                catch (Exception ex)
                {
                    ScavLibPlugin.Log.LogWarning(
                        $"[CustomItemBuilder] Failed to set override '{kv.Key}' on " +
                        $"'{_id}': {ex.Message}");
                }
            }
        }

        private Action<GameObject> ComposeOnSpawn(ItemContainerSettings containerSettings)
        {
            if (_onSpawnHooks.Count == 0 && _userOnSpawn == null && containerSettings == null) return null;

            var hooks = new List<Action<GameObject>>(_onSpawnHooks);
            var userHook = _userOnSpawn;
            string id = _id;

            return go =>
            {
                for (int i = 0; i < hooks.Count; i++)
                {
                    try { hooks[i]?.Invoke(go); }
                    catch (Exception ex)
                    {
                        ScavLibPlugin.Log.LogError(
                            $"[CustomItemBuilder] Template OnSpawn hook #{i} on '{id}' threw: {ex}");
                    }
                }
                if (containerSettings != null && go != null)
                    containerSettings.Apply(go.GetComponent<Container>());

                if (userHook != null)
                {
                    try { userHook(go); }
                    catch (Exception ex)
                    {
                        ScavLibPlugin.Log.LogError(
                            $"[CustomItemBuilder] User OnSpawn hook on '{id}' threw: {ex}");
                    }
                }
            };
        }

        private static void CopyInto(IDictionary<string, string> src,
                                     Dictionary<string, string> dst)
        {
            if (src == null) return;
            foreach (var kv in src) dst[kv.Key] = kv.Value;
        }
    }
}
