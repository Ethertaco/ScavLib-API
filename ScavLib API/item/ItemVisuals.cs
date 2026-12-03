using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using ScavLib.compat.ccl;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ScavLib.item
{
    /// <summary>Changes the appearance of one live item instance.</summary>
    public static class ItemVisuals
    {
        internal static readonly System.Reflection.FieldInfo LightLayers = AccessTools.Field(typeof(Light2D), "m_ApplyToSortingLayers");
        private static readonly System.Reflection.MethodInfo CreateWearSprites =
            AccessTools.DeclaredMethod(typeof(Wearable), nameof(Wearable.CreateSprites));
        private static readonly Type WearSpriteSwapType = CreateWearSprites.GetParameters().ElementAtOrDefault(1)?.ParameterType;
        private static readonly Dictionary<string, Sprite> WornById = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Dictionary<VanillaLimb, Sprite>> PartsById =
            new Dictionary<string, Dictionary<VanillaLimb, Sprite>>(StringComparer.Ordinal);

        /// <summary>Overrides native inventory slots. Pass null to restore the definition's icon.</summary>
        public static void SetIcon(Item item, Sprite sprite) => Get(item).SetIcon(sprite);

        /// <summary>Overrides this item's sprite when it is outside a wear slot.</summary>
        public static void SetSprite(Item item, Sprite sprite)
        {
            var visuals = Get(item);
            visuals.LooseSprite = sprite;
            visuals.ApplySprites();
        }

        /// <summary>Overrides the primary sprite when this item is worn.</summary>
        public static void SetWornSprite(Item item, Sprite sprite)
        {
            var visuals = Get(item);
            visuals.WornSprite = sprite;
            visuals.ApplySprites();
        }

        /// <summary>Changes the main worn sprite of all instances with this item ID. Null restores the registered sprite.</summary>
        public static void SetWornSprite(string id, Sprite sprite)
        {
            CheckWearableId(id);
            if (sprite) WornById[id] = sprite;
            else WornById.Remove(id);
            foreach (var item in WornInstances(id))
                Get(item).ApplySprites();
        }

        /// <summary>Adds or updates a worn attachment for all instances of an item. Null removes the override.</summary>
        public static void SetWornPart(string id, VanillaLimb limb, Sprite sprite)
        {
            CheckWearableId(id);
            if (!Enum.IsDefined(typeof(VanillaLimb), limb)) throw new ArgumentOutOfRangeException(nameof(limb));
            if (sprite)
            {
                if (!PartsById.TryGetValue(id, out var parts))
                    PartsById.Add(id, parts = new Dictionary<VanillaLimb, Sprite>());
                parts[limb] = sprite;
            }
            else if (PartsById.TryGetValue(id, out var parts) && parts.Remove(limb) && parts.Count == 0)
                PartsById.Remove(id);

            foreach (var item in WornInstances(id))
            {
                var wearable = item.GetComponent<Wearable>() ?? item.gameObject.AddComponent<Wearable>();
                RebuildWearParts(wearable, item.GetComponentInParent<Body>());
            }
        }

        internal static void RebuildWearParts(Wearable wearable, Body body)
        {
            // The full game takes an optional component that is absent from the demo assembly.
            var args = WearSpriteSwapType == null ? new object[] { body } : new object[] { body, wearable.GetComponent(WearSpriteSwapType) };
            CreateWearSprites.Invoke(wearable, args);
        }

        internal static bool TryGetDefinitionParts(string id, out IReadOnlyDictionary<VanillaLimb, Sprite> parts)
        {
            bool found = PartsById.TryGetValue(id, out var values);
            parts = values;
            return found;
        }

        internal static bool HasDefinitionPart(string id, VanillaLimb limb) =>
            PartsById.TryGetValue(id, out var parts) && parts.ContainsKey(limb);

        internal static Sprite GetDefinitionWornSprite(string id) => WornById.TryGetValue(id, out var sprite) ? sprite : null;

        internal static Sprite GetPrimaryOverride(Item item, bool worn)
        {
            if (item.TryGetComponent<ItemVisualOverrides>(out var visuals))
            {
                var sprite = worn ? visuals.WornSprite : visuals.LooseSprite;
                if (sprite) return sprite;
            }
            return worn ? GetDefinitionWornSprite(item.id) : null;
        }

        private static void CheckWearableId(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Provide an item ID.", nameof(id));
            if ((!CustomItemRegistry.TryGetRuntime(id, out var custom) || !custom.Info.wearable) &&
                (Item.GlobalItems == null || !Item.GlobalItems.TryGetValue(id, out var native) || !native.wearable))
                throw new ArgumentException($"'{id}' is not a registered wearable item.", nameof(id));
        }

        private static IEnumerable<Item> WornInstances(string id) =>
            Item.allItems.Where(item => item && item.id == id && item.transform.parent && item.transform.parent.TryGetComponent<Limb>(out _));

        /// <summary>Overrides the native secondary attachment for the selected limb. Pass null to clear it.</summary>
        public static bool SetWornPart(Item item, VanillaLimb limb, Sprite sprite)
        {
            var visuals = Get(item);
            string name = limb.ToName();
            bool native = item.TryGetComponent<Wearable>(out var slot) && slot.secondaryLimbs?.Contains(name) == true;
            bool declared = CustomItemRegistry.TryGetRuntime(item.id, out var definition) &&
                definition.Advanced?.WornParts.ContainsKey(limb) == true;
            if (!native && !declared && !CclContentBackend.HasWornPart(item.id, name)) return false;
            visuals.SetPart(name, sprite);
            return true;
        }

        /// <summary>Attaches or replaces one named Unity light. Configure the light type, shape, colour and intensity in the callback.</summary>
        public static Light2D SetLight(Item item, string id, Action<Light2D> configure, Vector2 offset = default,
            bool visibleInContainer = false)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Provide a light ID.", nameof(id));
            if (configure == null) throw new ArgumentNullException(nameof(configure));
            var visuals = Get(item);
            var node = new GameObject("SLA light " + id);
            node.SetActive(false);
            node.transform.SetParent(item.transform, false);
            node.transform.localPosition = offset;
            try
            {
                var light = node.AddComponent<Light2D>();
                LightLayers?.SetValue(light, SortingLayer.layers.Select(layer => layer.id).ToArray());
                configure(light);
                visuals.SetLight(id, node, visibleInContainer);
                return light;
            }
            catch
            {
                Object.Destroy(node);
                throw;
            }
        }

        public static bool RemoveLight(Item item, string id) => id != null && item &&
            item.TryGetComponent<ItemVisualOverrides>(out var visuals) && visuals.RemoveLight(id);

        internal static Sprite GetIcon(Item item) => item && item.TryGetComponent<ItemVisualOverrides>(out var visuals) ? visuals.Icon : null;

        internal static ItemVisualOverrides Get(Item item)
        {
            if (!item) throw new ArgumentNullException(nameof(item));
            return item.TryGetComponent<ItemVisualOverrides>(out var visuals) ? visuals : item.gameObject.AddComponent<ItemVisualOverrides>();
        }
    }

    internal sealed class ItemVisualOverrides : MonoBehaviour
    {
        internal Sprite Icon { get; private set; }
        internal Sprite LooseSprite, WornSprite;
        private Texture2D _ownedIconTexture;
        internal IEnumerable<KeyValuePair<string, (GameObject Node, bool VisibleInContainer)>> Lights => _lights;
        private readonly Dictionary<string, SpriteOverride> _parts = new Dictionary<string, SpriteOverride>(StringComparer.Ordinal);
        private readonly Dictionary<string, (GameObject Node, bool VisibleInContainer)> _lights =
            new Dictionary<string, (GameObject, bool)>(StringComparer.Ordinal);
        private readonly SpriteOverride _primary = new SpriteOverride();
        private Item _item;
        private SpriteRenderer _renderer;
        private Wearable _wearable;

        private void Awake()
        {
            _item = GetComponent<Item>();
            _renderer = GetComponent<SpriteRenderer>();
            _wearable = GetComponent<Wearable>();
        }

        private void LateUpdate()
        {
            ApplySprites();
            if (_lights.Count == 0) return;
            bool stored = _item.TryGetParentContainer(out _);
            foreach (var light in _lights.Values)
                if (light.Node) light.Node.SetActive(light.VisibleInContainer || !stored);
        }

        internal void SetIcon(Sprite sprite, Texture2D ownedTexture = null)
        {
            if (Icon == sprite && ownedTexture == null) return;
            ReleaseOwnedIcon();
            Icon = sprite;
            _ownedIconTexture = ownedTexture;
        }

        private void OnDestroy() => ReleaseOwnedIcon();

        private void ReleaseOwnedIcon()
        {
            if (!_ownedIconTexture) return;
            Destroy(Icon);
            Destroy(_ownedIconTexture);
            _ownedIconTexture = null;
        }

        internal void ApplySprites()
        {
            bool worn = transform.parent && transform.parent.TryGetComponent<Limb>(out _);
            var sprite = worn && !WornSprite ? ItemVisuals.GetDefinitionWornSprite(_item.id) : worn ? WornSprite : LooseSprite;
            if (sprite && TryGetComponent<patches.NativeItemAnimation>(out var animation)) animation.Refresh();
            _primary.Apply(_renderer, sprite);
            if (_parts.Count == 0 || !worn) return;
            if (!_wearable) _wearable = GetComponent<Wearable>();
            if (!_wearable || _wearable.secondaryLimbs == null || _wearable.secondaryObjects == null) return;
            foreach (var part in _parts)
            {
                int index = Array.IndexOf(_wearable.secondaryLimbs, part.Key);
                if (index < 0 || index >= _wearable.secondaryObjects.Length) continue;
                var attachment = _wearable.secondaryObjects[index];
                if (attachment && attachment.TryGetComponent<SpriteRenderer>(out var renderer))
                    part.Value.Apply(renderer, part.Value.Requested);
            }
        }

        internal void SetPart(string limb, Sprite sprite)
        {
            if (!_parts.TryGetValue(limb, out var part)) _parts.Add(limb, part = new SpriteOverride());
            part.Requested = sprite;
            ApplySprites();
            if (!sprite) _parts.Remove(limb);
        }

        internal void SetLight(string id, GameObject node, bool visibleInContainer)
        {
            RemoveLight(id);
            _lights.Add(id, (node, visibleInContainer));
            node.SetActive(visibleInContainer || !_item.TryGetParentContainer(out _));
        }

        internal bool RemoveLight(string id)
        {
            if (!_lights.TryGetValue(id, out var light)) return false;
            _lights.Remove(id);
            if (light.Node)
            {
                light.Node.SetActive(false);
                Destroy(light.Node);
            }
            return true;
        }

        private sealed class SpriteOverride
        {
            internal Sprite Requested;
            private Sprite _native, _written;
            private SpriteRenderer _renderer;

            internal void Apply(SpriteRenderer renderer, Sprite sprite)
            {
                if (!renderer) return;
                if (renderer != _renderer || renderer.sprite != _written) _native = renderer.sprite;
                else if (!sprite && _written) renderer.sprite = _native;
                _renderer = renderer;
                _written = sprite;
                if (sprite) renderer.sprite = sprite;
            }
        }
    }
}
