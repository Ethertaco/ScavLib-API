using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx.Bootstrap;
using HarmonyLib;
using ScavLib.compat.casmp;
using ScavLib.content;
using ScavLib.item;
using ScavLib.network;
using UnityEngine;

namespace ScavLib.compat.ccl
{
    /// <summary>Publishes SLA content through the CUCoreLib registries.</summary>
    internal sealed class CclContentBackend
    {
        internal const string PluginGuid = "net.cucorelib";
        private const string NativeBatteryCharge = "com.kanisuko.scavlib.nativeBatteryCharge";
        private const string NativeItemTemplate = "com.kanisuko.scavlib.nativeItemTemplate";
        private const string SharedItemOwner = "com.kanisuko.scavlib.roomItemOwner";
        private static readonly FieldInfo[] NativeItemFields =
            typeof(ItemInfo).GetFields(BindingFlags.Public | BindingFlags.Instance);
        private static readonly FieldInfo NoMaxCondition = typeof(RecipeItem).GetField("noMaxCondition",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

        private static CclContentBackend _instance;
        private static string _unavailableReason;
        internal static Assembly ApiAssembly => _instance?._items.Type.Assembly;
        internal static bool Initialized { get; private set; }
        internal static bool Selected { get; private set; }
        internal static string UnavailableReason => Selected && _instance == null ? _unavailableReason : null;
        internal static string Description => !Selected ? "SLA" :
            _instance != null ? "CUCoreLib" : $"CUCoreLib unavailable ({UnavailableReason})";

        private readonly Registry _items;
        private readonly Registry _liquids;
        private readonly Registry _recipes;
        private readonly Type _liquidInfoType;
        private readonly FieldInfo _liquidDescription;
        private readonly MethodInfo _convertItem;
        private readonly MethodInfo _addSpawnComponent;
        private readonly Func<string, Vector3, Quaternion, float?, GameObject> _instantiateItem;
        private delegate bool ItemIconLookup(string id, out Sprite sprite);
        private readonly Func<string, GameObject> _resolveItemPrefab;
        private readonly ItemIconLookup _resolveItemIcon;
        private readonly FieldInfo _itemTemplateRoot;
        private readonly PropertyInfo _destroyAtZeroCondition;
        private readonly FieldInfo _liquidMask;
        private readonly FieldInfo _container;
        private readonly FieldInfo _deviceBattery;
        private readonly FieldInfo _deviceLight;
        private readonly FieldInfo _secondarySprites;
        private readonly FieldInfo _customData;
        private readonly ISet<string> _snapshotOnlyItems;
        private readonly ISet<string> _snapshotOnlyLiquids;
        private readonly Dictionary<string, string> _nativeBatteries =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, FieldInfo> _liquidFields;
        private ConditionalWeakTable<Recipe, RecipeCopy> _recipeCopies;
        internal static bool UsesRecipeCopies => _instance?._recipeCopies != null;
        private readonly FieldInfo _metamorphicDrop;

        private sealed class RecipeCopy
        {
            internal Recipe Published;
        }

        private CclContentBackend(Assembly assembly)
        {
            var itemInfo = assembly.GetType("CUCoreLib.Data.CustomItemInfo", throwOnError: true);
            _metamorphicDrop = itemInfo.GetField("MetamorphicDrop", BindingFlags.Public | BindingFlags.Instance);
            _liquidInfoType = assembly.GetType("CUCoreLib.Data.CustomLiquidInfo", throwOnError: true);
            _liquidDescription = FindField(_liquidInfoType, "description", typeof(string));
            _items = new Registry(assembly, "ItemRegistry", typeof(string), itemInfo, typeof(string), itemInfo, typeof(Sprite));
            _snapshotOnlyItems = AccessTools.Field(_items.Type, "SnapshotOnlyIds")?.GetValue(null) as ISet<string>;
            _liquids = new Registry(assembly, "LiquidRegistry", typeof(string), _liquidInfoType, typeof(string), _liquidInfoType);
            _snapshotOnlyLiquids = AccessTools.Field(_liquids.Type, "SnapshotOnlyIds")?.GetValue(null) as ISet<string>;
            _recipes = new Registry(assembly, "RecipeRegistry", typeof(Recipe), null, typeof(Recipe));
            _convertItem = FindMethod(_items.Type, "ToCustomItemInfo", itemInfo, typeof(ItemInfo));
            _addSpawnComponent = itemInfo.GetMethod("AddSpawnComponent", new[] { typeof(Type) });
            var instantiate = assembly.GetType("CUCoreLib.Helpers.CustomInstantiate", throwOnError: true);
            _itemTemplateRoot = AccessTools.Field(instantiate, "_templateRoot");
            _resolveItemPrefab = instantiate.GetMethod("ResolvePrefab", new[] { typeof(string) })
                ?.CreateDelegate(typeof(Func<string, GameObject>)) as Func<string, GameObject>;
            _resolveItemIcon = _items.Type.GetMethod("TryGetIcon", new[] { typeof(string), typeof(Sprite).MakeByRefType() })
                ?.CreateDelegate(typeof(ItemIconLookup)) as ItemIconLookup;
            _instantiateItem = (Func<string, Vector3, Quaternion, float?, GameObject>)FindMethod(instantiate,
                "InstantiateReturn", typeof(GameObject), typeof(string), typeof(Vector3), typeof(Quaternion), typeof(float?))
                .CreateDelegate(typeof(Func<string, Vector3, Quaternion, float?, GameObject>));
            _destroyAtZeroCondition = itemInfo.GetProperty(nameof(ItemInfo.destroyAtZeroCondition),
                BindingFlags.Public | BindingFlags.Instance);
            if (_destroyAtZeroCondition?.PropertyType != typeof(bool) || _destroyAtZeroCondition.GetSetMethod() == null)
                throw new MissingMemberException(itemInfo.FullName, nameof(ItemInfo.destroyAtZeroCondition));
            _liquidMask = FindField(itemInfo, "LiquidMask", typeof(Sprite));
            var containerInfo = assembly.GetType("CUCoreLib.Data.ContainerProperties", throwOnError: true);
            _container = FindField(itemInfo, "Container", containerInfo);
            _deviceBattery = FindField(itemInfo, "Battery", assembly.GetType("CUCoreLib.Data.BatteryProperties", throwOnError: true));
            _deviceLight = FindField(itemInfo, "Light", assembly.GetType("CUCoreLib.Data.LightProperties", throwOnError: true));
            _secondarySprites = FindField(itemInfo, "MultiWornSprites", typeof(Dictionary<string, Sprite>));
            _customData = FindField(itemInfo, "CustomData", typeof(Dictionary<string, object>));
            _liquidFields = new Dictionary<string, FieldInfo>();

            foreach (var field in typeof(LiquidType).GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                var target = field.Name == nameof(LiquidType.localeName) ? "name" : field.Name;
                _liquidFields.Add(field.Name, FindField(_liquidInfoType, target, field.FieldType));
            }
        }

        internal static bool SupportsVersion(Version version) =>
            version != null && version.Major == 1 && version.Minor >= 1 && version.Minor <= 2;

        internal static void Initialize(Harmony harmony)
        {
            Initialized = true;
            if (!Chainloader.PluginInfos.TryGetValue(PluginGuid, out var plugin))
                return;

            Selected = true;
            try
            {
                if (plugin.Instance == null)
                {
                    _unavailableReason = "the CUCoreLib plugin did not finish startup";
                    return;
                }

                Assembly assembly = plugin.Instance.GetType().Assembly;
                Version version = assembly.GetName().Version;
                if (!SupportsVersion(version))
                {
                    _unavailableReason = $"CUCoreLib {version} has not been matched to this adapter";
                    return;
                }
                var backend = new CclContentBackend(assembly);
                if (version.Minor == 2)
                    backend.TrackRecipeCopies(harmony);
                _instance = backend;
            }
            catch (Exception ex)
            {
                _unavailableReason = ex.GetBaseException().Message;
            }
        }

        internal static bool TryRegisterItem(CustomItem item, out string error)
        {
            if (_instance == null)
                return Fail(out error, _unavailableReason);
            if (GetInstalledItemHookError(item.OnSpawn != null, item.SpawnComponents.Count != 0) is string hookError)
                return Fail(out error, hookError);

            var prefab = PrefabTemplateCache.Resolve(item.TemplateId) as GameObject;
            float capacity = (item.Info as LiquidItemInfo)?.capacity ?? 0f;
            if (GetItemTemplateError(item.TemplateId, item.Info, prefab, item.Info.wearable, capacity,
                    item.ContainerSettings != null, item.Advanced) is string templateError)
                return Fail(out error, templateError);
            if (!ScavLibPlugin.PatchStatus.TryGetValue(nameof(CclNativeItemTemplatePatch), out bool installed) || !installed)
                return Fail(out error, "The CUCoreLib native item template adapter could not load.");

            var container = prefab.GetComponent<Container>();
            var wearable = prefab.GetComponent<Wearable>();
            var battery = item.Info as BatteryInfo;
            var device = prefab.GetComponent<BatteryItem>();
            bool flashlight = item.TemplateId == "flashlight" && device;
            ItemInfo converted = null;
            bool registered = _instance.Publish(_instance._items, item.Id, item.Owner, () =>
            {
                converted = (ItemInfo)_instance._convertItem.Invoke(null, new object[] { item.Info });
                // CCL's converter copies the native field. Its setter marks the value explicit
                // so registration keeps the template or builder's policy when the item empties.
                _instance._destroyAtZeroCondition.SetValue(converted, item.Info.destroyAtZeroCondition);
                _instance._liquidMask.SetValue(converted, item.LiquidFillSprite);
                if (item.MetamorphicDrop.HasValue)
                    _instance._metamorphicDrop?.SetValue(converted, item.MetamorphicDrop);
                if (container != null)
                    _instance.SetContainer(converted, container, item.ContainerSettings);
                if (wearable != null || item.Advanced?.WornParts.Count > 0 || item.Advanced?.WornOffset.HasValue == true)
                    _instance.SetWearableSprites(converted, wearable, prefab, item);
                if (item.Art?.PrimarySortOrder is int primary && item.Art.SecondarySortOrder == primary)
                    converted.GetType().GetField("WearableSortingOrder")?.SetValue(converted, primary);
                if (device && (flashlight || item.Advanced?.Battery != null))
                    _instance.SetDeviceBattery(converted, device, item.Advanced?.Battery);
                if (flashlight || item.Advanced?.AttachItemLight == true)
                    _instance.SetItemLight(converted, prefab, item.Advanced?.Light, item.Advanced?.AttachItemLight == true);
                foreach (var component in item.SpawnComponents)
                    _instance._addSpawnComponent.Invoke(converted, new object[] { component });

                // CCL carries CustomData through its item snapshots. The game's battery
                // slot uses BatteryInfo, which is separate from CCL's device properties.
                if (battery != null)
                    _instance.GetCustomData(converted)[NativeBatteryCharge] = battery.maxCharge;
                _instance.GetCustomData(converted)[NativeItemTemplate] = item.TemplateId;
                if (RoomContent.SharesItem(item.Id, item.Owner))
                    _instance.GetCustomData(converted)[SharedItemOwner] = item.Owner;
                Sprite icon = item.Sprite != null ? item.Sprite : prefab.GetComponent<SpriteRenderer>()?.sprite;
                return new object[] { item.Id, converted, icon };
            }, out error);
            if (!registered)
                return false;

            if (battery != null)
            {
                _instance._nativeBatteries[item.Id] = item.TemplateId;
                _instance.RestoreBatteryDefinition(item.Id, converted);
            }
            else
            {
                _instance._nativeBatteries.Remove(item.Id);
            }
            return true;
        }

        internal static string GetInstalledItemHookError(bool spawnHook, bool spawnComponents)
        {
            if (_instance == null) return null;
            if (spawnHook && (!ScavLibPlugin.PatchStatus.TryGetValue(nameof(CclItemSpawnPatch), out var applied) || !applied))
                return "The CUCoreLib item spawn patch is unavailable for this item's OnSpawn callback.";
            if (spawnComponents && _instance._addSpawnComponent == null)
                return "The CUCoreLib backend does not expose spawn component registration.";
            return null;
        }

        internal static string GetItemTemplateError(string id, ItemInfo info, GameObject prefab,
            bool wearable, float capacity, bool containerSettings, AdvancedItemSettings advanced = null)
        {
            if (prefab == null || prefab.GetComponent<Item>() == null)
                return $"Template '{id}' has no item prefab.";
            bool container = prefab.GetComponent<Container>() != null;
            bool flashlight = id == "flashlight" && prefab.GetComponent<BatteryItem>() != null;
            if (!flashlight && !SupportsNativeItemComponents(prefab, advanced) && !SupportsTemplate(id, info, prefab, container, wearable, capacity))
                return $"Template '{id}' has no compatible CUCoreLib representation.";
            return containerSettings && !container ? $"Template '{id}' has no container for its overrides." : null;
        }

        private static bool SupportsNativeItemComponents(GameObject prefab, AdvancedItemSettings advanced) =>
            prefab.GetComponent<GunScript>() != null || prefab.GetComponent<AmmoScript>() != null ||
            advanced?.Syringe.HasValue == true || advanced?.Tool != null;

        internal static string ResolveNativeItemTemplate(ItemInfo info)
        {
            if (info == null || _instance == null || !_instance._customData.DeclaringType.IsInstanceOfType(info)) return null;
            return _instance.GetCustomData(info)?.TryGetValue(NativeItemTemplate, out var value) == true && value is string id
                ? id : null;
        }

        private static bool SupportsTemplate(string id, ItemInfo info, GameObject prefab,
            bool container, bool wearable, float capacity)
        {
            if (info is BatteryInfo)
                return prefab.GetComponent<BatteryItem>() == null &&
                    (id == "smallbattery" || id == "mediumbattery" || id == "largebattery");
            if (info is LiquidItemInfo && capacity > 0f)
                return id == "waterbottle" || id == "canteen";
            if ((container || wearable) &&
                prefab.GetComponent<BatteryItem>() == null && prefab.GetComponent<WaterContainerItem>() == null)
                return true;
            // Plain definitions retain the callbacks and prefab selected by the SLA author.
            return info.GetType() == typeof(ItemInfo) && !wearable;
        }

        private void SetContainer(ItemInfo definition, Container template, ItemContainerSettings overrides)
        {
            var properties = Activator.CreateInstance(_container.FieldType);
            SetContainerField(properties, "Capacity", overrides?.Capacity ?? template.maxWeight);
            SetContainerField(properties, "MaxWeightPerItem", overrides?.MaxWeightPerItem ?? template.maxWeightPerItem);
            SetContainerField(properties, "EncumbranceReduction", overrides?.EncumbranceMultiplier ?? template.encumberanceMult);
            SetContainerField(properties, "ItemsVisible", overrides?.ItemsVisible ?? template.itemsVisible);
            var tags = overrides?.TagRestriction ?? template.tagRestriction;
            SetContainerField(properties, "TagRestriction", tags == null ? null : (string[])tags.Clone());
            _container.SetValue(definition, properties);
        }

        private static void SetContainerField<T>(object properties, string field, T value) =>
            FindField(properties.GetType(), field, typeof(T)).SetValue(properties, value);

        private void SetDeviceBattery(ItemInfo definition, BatteryItem slot, DeviceBatteryOptions overrides)
        {
            var battery = Activator.CreateInstance(_deviceBattery.FieldType);
            SetContainerField(battery, "Preset", overrides?.Preset ?? slot.preset);
            SetContainerField(battery, "SpawnWithBattery", overrides?.SpawnWithBattery ?? !slot.notSpawnWithBattery);
            if (overrides?.InitialCharge is float charge)
                SetContainerField(battery, "StartCharge", charge);
            _deviceBattery.SetValue(definition, battery);
        }

        private void SetItemLight(ItemInfo definition, GameObject prefab, FlashlightLightOptions overrides, bool attachItemLight)
        {
            var source = attachItemLight ? FlashlightLightOptions.FindItemLight(prefab) : FlashlightLightOptions.FindLight(prefab);
            if (source == null && !attachItemLight)
                throw new InvalidOperationException("The vanilla flashlight has no light component.");
            var light = Activator.CreateInstance(_deviceLight.FieldType);
            SetContainerField(light, "Intensity", overrides?.Intensity ?? source?.intensity ?? FlashlightLightOptions.DefaultItemIntensity);
            SetContainerField(light, "Color", overrides?.Color ?? source?.color ?? Color.white);
            SetContainerField(light, "FalloffIntensity", overrides?.Falloff ?? source?.falloffIntensity ?? .5f);
            SetContainerField(light, "PointLightOuterRadius", overrides?.OuterRadius ?? source?.pointLightOuterRadius ?? FlashlightLightOptions.DefaultItemRadius);
            SetContainerField(light, "PointLightInnerRadius", overrides?.InnerRadius ?? source?.pointLightInnerRadius ?? 0f);
            SetContainerField(light, "PointLightOuterAngle", overrides?.OuterAngle ?? source?.pointLightOuterAngle ?? FlashlightLightOptions.FullAngle);
            SetContainerField(light, "PointLightInnerAngle", overrides?.InnerAngle ?? source?.pointLightInnerAngle ?? FlashlightLightOptions.FullAngle);
            var lightType = _deviceLight.FieldType.GetField("LightType", BindingFlags.Public | BindingFlags.Instance);
            lightType.SetValue(light, Enum.Parse(lightType.FieldType, source?.lightType.ToString() ?? "Point"));
            if (source && source.volumeIntensityEnabled)
                SetContainerField<float?>(light, "VolumeIntensity", source.volumeIntensity);
            SetContainerField(light, "Enabled", source?.enabled ?? true);
            SetContainerField(light, "AddLightItem", attachItemLight || prefab.GetComponent<LightItem>() != null);
            SetContainerField(light, "Offset", overrides?.Offset ?? (source ? (Vector2)source.transform.localPosition : Vector2.zero));
            SetContainerField(light, "Rotation", overrides?.Rotation ?? source?.transform.localEulerAngles.z ?? 0f);
            _deviceLight.SetValue(definition, light);
        }

        private void SetWearableSprites(ItemInfo definition, Wearable template, GameObject prefab, CustomItem item)
        {
            var sprites = (Dictionary<string, Sprite>)_secondarySprites.GetValue(definition);
            int length = Math.Min(template?.secondaryLimbs?.Length ?? 0, template?.secondaryLimbSprites?.Length ?? 0);
            for (int i = 0; i < length; i++)
            {
                string limb = template.secondaryLimbs[i];
                Sprite sprite = template.secondaryLimbSprites[i];
                if (!string.IsNullOrEmpty(limb) && sprite != null)
                    sprites[limb] = sprite;
            }
            if (item.Advanced == null) return;
            if (item.Advanced.WornParts.Count > 0)
            {
                var offsets = new Dictionary<string, Vector2>();
                foreach (var part in item.Advanced.WornParts)
                {
                    string limb = part.Key.ToName();
                    sprites[limb] = part.Value.Sprite;
                    offsets[limb] = part.Value.Offset;
                }
                SetContainerField(definition, "MultiWornSpriteOffsets", offsets);
            }
            if (item.Advanced.WornOffset.HasValue)
            {
                SetContainerField(definition, "WornSprite", item.Sprite ?? prefab.GetComponent<SpriteRenderer>()?.sprite);
                SetContainerField(definition, "WornSpriteOffset", item.Advanced.WornOffset.Value);
            }
        }

        internal static void RestoreBatteryDefinitions()
        {
            if (_instance == null)
                return;

            foreach (string id in _instance._nativeBatteries.Keys)
            {
                if (_instance._items.TryGetInfo(id, out var info))
                    _instance.RestoreBatteryDefinition(id, (ItemInfo)info);
            }
        }

        internal static bool TryGetBatteryTemplate(string id, out string template)
        {
            template = null;
            return _instance != null && !string.IsNullOrEmpty(id) &&
                _instance._nativeBatteries.TryGetValue(id, out template);
        }

        internal static void MarkSharedItem(string owner, string id)
        {
            if (_instance != null && CustomItemRegistry.TryGet(id, out var item) &&
                string.Equals(item.Owner, owner, StringComparison.OrdinalIgnoreCase) && _instance._items.TryGetInfo(id, out var info))
                _instance.GetCustomData((ItemInfo)info)[SharedItemOwner] = owner;
        }

        internal static bool TryGetSharedItemSnapshot(string id, out ItemInfo info, out string owner)
        {
            info = null;
            owner = null;
            if (_instance?._snapshotOnlyItems?.Contains(id) != true || !_instance._items.TryGetInfo(id, out var entry) ||
                !(_instance.GetCustomData((ItemInfo)entry)?.TryGetValue(SharedItemOwner, out var value) == true &&
                    value is string declaredOwner && RoomModCompatibility.ValidGuid(declaredOwner))) return false;
            info = (ItemInfo)entry;
            owner = declaredOwner;
            return true;
        }

        internal static GameObject InstantiateBattery(string id, Vector3 position, Quaternion rotation) =>
            _instance._instantiateItem(id, position, rotation, null);

        internal static MethodInfo FindRecipeResultPrefix() =>
            _instance?._recipes.Type.Assembly.GetType("CUCoreLib.Patches.RecipeRegistryPatches", throwOnError: true)
                .GetMethod("SpawnCustomResult", BindingFlags.Static | BindingFlags.NonPublic, null,
                    new[] { typeof(RecipeResult), typeof(int) }, null);

        private Dictionary<string, object> GetCustomData(ItemInfo definition) =>
            (Dictionary<string, object>)_customData.GetValue(definition);

        private void RestoreBatteryDefinition(string id, ItemInfo published)
        {
            if (Item.GlobalItems == null || !Item.GlobalItems.TryGetValue(id, out var current) ||
                !ReferenceEquals(current, published) ||
                GetCustomData(published)?.TryGetValue(NativeBatteryCharge, out var value) != true ||
                !float.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out float charge) || float.IsNaN(charge) || float.IsInfinity(charge))
                return;

            // Mirror only exact CCL definitions for registered SLA battery IDs.
            var stats = new BatteryInfo { maxCharge = charge };
            foreach (var field in NativeItemFields)
                field.SetValue(stats, field.GetValue(published));
            stats.SetTags();
            Item.GlobalItems[id] = stats;
        }

        internal static bool TryRegisterLiquid(string id, LiquidType liquid, string owner, string name, string description,
            bool includeInCans, bool includeInBarrels, bool danger, LiquidType.OnHealthUse onApplyToLimb,
            LiquidType.OnHealthUse onInject, out string error)
        {
            if (_instance == null)
                return Fail(out error, _unavailableReason);

            return _instance.Publish(_instance._liquids, id, owner, () =>
            {
                var info = Activator.CreateInstance(_instance._liquidInfoType);
                foreach (var field in typeof(LiquidType).GetFields(BindingFlags.Public | BindingFlags.Instance))
                {
                    var value = field.Name == nameof(LiquidType.localeName) ? name : field.GetValue(liquid);
                    if (value is List<CraftingQuality> qualities)
                        value = new List<CraftingQuality>(qualities);
                    _instance._liquidFields[field.Name].SetValue(info, value);
                }
                _instance._liquidDescription.SetValue(info, description);
                if (onApplyToLimb != null)
                    SetLiquidOption(info, "onApplyToLimb", onApplyToLimb);
                if (onInject != null)
                    SetLiquidOption(info, "onInject", onInject);
                if (!includeInBarrels)
                    SetLiquidOption(info, "unobtainable", true);
                var canOption = AccessTools.Field(info.GetType(), "nondescriptDangerous");
                if (canOption?.FieldType == typeof(bool?)) canOption.SetValue(info, danger || !includeInCans);
                return new[] { id, info };
            }, out error);
        }

        private static void SetLiquidOption<T>(object info, string name, T value) =>
            FindField(info.GetType(), name, typeof(T)).SetValue(info, value);

        internal static MethodInfo GetItemAdjustmentTarget() => _instance?._items.Type.GetMethod("Register",
            new[] { typeof(string), _instance._items.Register.GetParameters()[1].ParameterType });

        internal static ItemInfo GetReloadItem(string id) =>
            _instance != null && _instance._items.TryGetInfo(id, out var info) ? info as ItemInfo : null;

        internal static bool HasWornPart(string id, string limb) => GetReloadItem(id) is ItemInfo info &&
            _instance._secondarySprites.GetValue(info) is Dictionary<string, Sprite> sprites && sprites.ContainsKey(limb);

        internal static void CaptureReload(ContentReloadTransaction transaction, string owner)
        {
            if (!Selected) return;
            if (_instance != null) transaction.Capture(_instance._nativeBatteries);
            foreach (string registry in new[] { "LocaleRegistry", "RecipeRegistry", "LiquidRegistry", "ItemRegistry" })
            {
                var (entries, replace) = CaptureReloadEntries(registry, owner);
                transaction.Add(() => replace(entries));
            }
        }

        private static (object Entries, Action<object> Replace) CaptureReloadEntries(string registry, string owner)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            var type = ApiAssembly.GetType("CUCoreLib.Registries." + registry, throwOnError: true);
            var capture = type.GetMethod("CaptureOwnerEntries", flags);
            var clear = type.GetMethod("ClearOwnerEntries", flags);
            var restore = type.GetMethod("RestoreOwnerEntries", flags);
            var begin = type.GetMethod("BeginOwnerRegistration", flags);
            if (capture == null || clear == null || restore == null || begin == null)
                throw new InvalidOperationException($"CCL '{registry}' does not provide the reload rollback hooks.");
            var ownerArgs = new object[] { owner };
            object snapshot = capture.Invoke(null, ownerArgs);
            void Replace(object entries)
            {
                clear.Invoke(null, new object[] { owner, null });
                using ((IDisposable)begin.Invoke(null, ownerArgs))
                    restore.Invoke(null, new[] { owner, entries });
            }
            return (snapshot, Replace);
        }

        internal static void PruneReloadEntries(string registry, string owner, string[] ids)
        {
            if (!Selected || ids.Length == 0) return;
            var (entries, replace) = CaptureReloadEntries(registry, owner);
            var rows = (IDictionary)entries;
            int before = rows.Count;
            foreach (string id in ids) rows.Remove(id);
            if (rows.Count != before) replace(rows);
        }

        internal static void PruneReloadRecipes(string owner, HashSet<Recipe> templates)
        {
            if (!Selected || templates.Count == 0) return;
            var (entries, replace) = CaptureReloadEntries("RecipeRegistry", owner);
            var rows = (List<Recipe>)entries;
            if (rows.RemoveAll(templates.Contains) != 0) replace(rows);
        }

        internal static void PruneReloadLocales(string owner, string[] liquids)
        {
            if (!Selected || liquids.Length == 0) return;
            var (entries, replace) = CaptureReloadEntries("LocaleRegistry", owner);
            var rows = (Dictionary<int, Dictionary<string, string>>)entries;
            var category = ApiAssembly.GetType("CUCoreLib.Registries.LocaleRegistry+LocaleCategory", throwOnError: true);
            int liquid = Convert.ToInt32(Enum.Parse(category, "Liquid"), CultureInfo.InvariantCulture);
            if (!rows.TryGetValue(liquid, out var text)) return;
            int before = text.Count;
            foreach (string id in liquids)
            {
                text.Remove(id);
                text.Remove(id + "dsc");
            }
            if (text.Count != before) replace(rows);
        }

        internal static void ForgetReloadItem(string id) => _instance?._nativeBatteries.Remove(id);

        internal static bool IsParkedItemTemplate(Transform transform) =>
            _instance?._itemTemplateRoot?.GetValue(null) is Transform root && root && transform.IsChildOf(root);

        internal static bool TryGetItemPrefab(string id, out GameObject prefab)
        {
            prefab = _instance?._items.HasEntry(id) == true && _instance.CanResolveSnapshotItem(id)
                ? _instance._resolveItemPrefab?.Invoke(id) : null;
            return prefab != null;
        }

        internal static bool TryGetItemIcon(string id, out Sprite sprite)
        {
            sprite = null;
            return _instance?._items.HasEntry(id) == true && _instance.CanResolveSnapshotItem(id) &&
                _instance._resolveItemIcon?.Invoke(id, out sprite) == true && sprite != null;
        }

        // CCL clears its room registry on the next scene setup, after Together reports the disconnect.
        private bool CanResolveSnapshotItem(string id) => _snapshotOnlyItems?.Contains(id) != true ||
            (TogetherSession.IsRemoteClient && TogetherSession.IsConnected);

        internal static bool IsSnapshotLiquid(string id) => _instance?._snapshotOnlyLiquids?.Contains(id) == true;

        internal static bool TryGetReloadLiquid(string id, string field, out object info, out FieldInfo member)
        {
            info = null;
            member = null;
            return _instance != null && _instance._liquids.TryGetInfo(id, out info) &&
                _instance._liquidFields.TryGetValue(field, out member);
        }

        private void TrackRecipeCopies(Harmony harmony)
        {
            var clone = _recipes.Type.GetMethod("CloneRecipe", BindingFlags.Static | BindingFlags.NonPublic,
                null, new[] { typeof(Recipe) }, null);
            if (clone == null || clone.ReturnType != typeof(Recipe))
                throw new MissingMethodException(_recipes.Type.FullName, "CloneRecipe(Recipe)");
            harmony.Patch(clone, postfix: new HarmonyMethod(typeof(CclContentBackend), nameof(RecordRecipeCopy)));
            _recipeCopies = new ConditionalWeakTable<Recipe, RecipeCopy>();
        }

        private static void RecordRecipeCopy(Recipe __0, Recipe __result)
        {
            if (_instance?._recipeCopies?.TryGetValue(__0, out var copy) != true) return;

            // Preserve native ingredient rules on SLA templates before CCL publishes the copy.
            if (NoMaxCondition != null)
            {
                for (int i = 0; i < __0.items.Count; i++)
                    NoMaxCondition.SetValue(__result.items[i], NoMaxCondition.GetValue(__0.items[i]));
            }
            copy.Published = __result;
            recipe.RecipeAccess.Copy(__0, __result);
        }

        internal static Recipe ResolveRecipe(Recipe template)
        {
            if (_instance?._recipeCopies?.TryGetValue(template, out var copy) == true &&
                copy.Published != null && Recipes.recipes?.Contains(copy.Published) == true)
                return copy.Published;
            return template;
        }

        internal static void CaptureRecipeCopies(ContentReloadTransaction transaction, IEnumerable<Recipe> templates)
        {
            var copies = _instance?._recipeCopies;
            if (copies == null) return;
            foreach (var template in templates)
            {
                if (!copies.TryGetValue(template, out var copy)) continue;
                // Restoring CCL's registry can publish a new clone before the game list rolls back.
                var published = copy.Published;
                transaction.Add(() => copy.Published = published);
            }
        }

        internal static bool TryRegisterRecipe(Recipe recipe, string owner, out string error)
        {
            if (_instance == null)
                return Fail(out error, _unavailableReason);

            _instance._recipeCopies?.GetValue(recipe, _ => new RecipeCopy());
            if (!_instance.Publish(_instance._recipes, recipe, owner, () => new object[] { recipe }, out error))
                return false;
            return Recipes.recipes.Contains(ResolveRecipe(recipe)) ||
                Fail(out error, "CUCoreLib did not add the recipe to the game list. An equivalent recipe may already exist.");
        }

        internal static bool ContainsRecipeReference(string id, bool liquid) => _instance != null &&
            (liquid ? _instance._liquids : _instance._items).HasEntry(id);

        internal static bool TryGetContentOwner(string id, bool liquid, out string owner)
        {
            owner = null;
            if (_instance == null) return false;
            var registry = liquid ? _instance._liquids : _instance._items;
            return registry.TryGetOwner(id, out owner) || registry.HasEntry(id);
        }

        internal static bool TryGetRecipeOwner(Recipe recipe, out string owner)
        {
            owner = null;
            return _instance != null && _instance._recipes.TryGetOwner(recipe, out owner);
        }

        private bool Publish(Registry registry, object key, string owner, Func<object[]> buildArgs, out string error)
        {
            if (key is string id && (string.IsNullOrWhiteSpace(id) || id != id.Trim()))
                return Fail(out error, "Content IDs must be non-empty and have no leading or trailing whitespace.");
            if (string.IsNullOrWhiteSpace(owner))
                return Fail(out error, ContentRegistrationResult.MissingOwnerError);

            try
            {
                string ownerId = ContentRegistrationResult.ResolveOwner(owner);
                bool hasOwner = registry.TryGetOwner(key, out var existingOwner);
                if (hasOwner && registry == _recipes)
                    return Fail(out error, $"CUCoreLib already has the same recipe result and ingredients under '{existingOwner}'. " +
                        "Its recipe key does not distinguish INT, category, or the repair, visibility and liquid-drain flags.");
                if (hasOwner && !string.Equals(existingOwner, ownerId, StringComparison.OrdinalIgnoreCase))
                    return Fail(out error, $"The CUCoreLib entry already belongs to '{existingOwner}'.");
                if (!hasOwner && registry.HasEntry(key))
                    return Fail(out error, "The CUCoreLib entry already exists without a known owner.");

                using (var scope = (IDisposable)registry.BeginScope.Invoke(null, new object[] { ownerId }))
                {
                    registry.Register.Invoke(null, buildArgs());
                }

                if (!registry.TryGetOwner(key, out var registeredOwner) ||
                    !string.Equals(registeredOwner, ownerId, StringComparison.OrdinalIgnoreCase))
                    return Fail(out error, "CUCoreLib did not accept the registration. Check the referenced content IDs.");

                error = null;
                return true;
            }
            catch (Exception ex)
            {
                return Fail(out error, ex.GetBaseException().Message);
            }
        }

        private static bool Fail(out string error, string message)
        {
            error = message ?? "The CUCoreLib backend could not be initialized.";
            return false;
        }

        private static MethodInfo FindMethod(Type type, string name, Type result, params Type[] parameters)
        {
            var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, parameters, null);
            if (method == null || method.ReturnType != result)
                throw new MissingMethodException(type.FullName, name);
            return method;
        }

        private static FieldInfo FindField(Type type, string name, Type fieldType)
        {
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
            if (field == null || field.FieldType != fieldType)
                throw new MissingFieldException(type.FullName, name);
            return field;
        }

        private sealed class Registry
        {
            internal Type Type { get; }
            internal MethodInfo Register { get; }
            internal MethodInfo BeginScope { get; }
            private readonly MethodInfo _tryGetOwner;
            private readonly MethodInfo _tryGetInfo;

            internal Registry(Assembly assembly, string name, Type keyType, Type infoType, params Type[] arguments)
            {
                Type = assembly.GetType("CUCoreLib.Registries." + name, throwOnError: true);
                Register = FindMethod(Type, "Register", typeof(void), arguments);
                BeginScope = FindMethod(Type, "BeginOwnerRegistration", typeof(IDisposable), typeof(string));
                _tryGetOwner = FindMethod(Type, "TryGetOwnerModGuid", typeof(bool), keyType, typeof(string).MakeByRefType());
                if (infoType != null)
                    _tryGetInfo = FindMethod(Type, "TryGetCustomInfo", typeof(bool), keyType, infoType.MakeByRefType());
            }

            internal bool HasEntry(object key) => TryGetInfo(key, out _);

            internal bool TryGetInfo(object key, out object info)
            {
                var args = new[] { key, null };
                bool found = _tryGetInfo != null && (bool)_tryGetInfo.Invoke(null, args);
                info = args[1];
                return found;
            }

            internal bool TryGetOwner(object key, out string owner)
            {
                var args = new[] { key, null };
                bool found = (bool)_tryGetOwner.Invoke(null, args);
                owner = args[1] as string;
                return found;
            }
        }
    }
}
