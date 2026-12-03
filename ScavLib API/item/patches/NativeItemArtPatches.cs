using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using ScavLib.assets;
using ScavLib.compat.ccl;
using UnityEngine;
using UnityEngine.UI;

namespace ScavLib.item.patches
{
    [HarmonyPatch]
    internal static class NativeItemArtPatches
    {
        private static readonly ConditionalWeakTable<Image, InventoryAnimation> Inventory =
            new ConditionalWeakTable<Image, InventoryAnimation>();

        internal static NativeItemArt Find(Item item) =>
            item && CustomItemRegistry.TryGetRuntime(item.id, out var custom) ? custom.Art : null;

        [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyAfter(CclContentBackend.PluginGuid)]
        [HarmonyPatch(typeof(InvButton), nameof(InvButton.UpdateGraphic))]
        private static void UpdateSlot(InvButton __instance)
        {
            var item = __instance.GetItem();
            var art = Find(item);
            Sprite icon = ItemVisuals.GetIcon(item);
            UpdateImage(__instance.itemImg, item, icon ? null : art?.Icon, __instance.maxImageSize);
            if (icon && __instance.itemImg && __instance.itemImg.enabled)
            {
                __instance.itemImg.sprite = icon;
                FitImage(__instance.itemImg, __instance.maxImageSize);
            }
            UpdateImage(__instance.waterFill, item, art?.LiquidMask, __instance.maxImageSize);
            if (art?.IconSize.HasValue == true || art?.IconScale.HasValue == true)
            {
                Resize(__instance.itemImg);
                Resize(__instance.waterFill);
            }

            void Resize(Image image)
            {
                if (image && image.enabled)
                    image.rectTransform.sizeDelta = (art.IconSize ?? image.rectTransform.sizeDelta) * (art.IconScale ?? 1f);
            }
        }

        [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyAfter(CclContentBackend.PluginGuid)]
        [HarmonyPatch(typeof(Item), "get_totalWeight")]
        private static void AdjustConditionWeight(Item __instance, ref float __result)
        {
            if (__instance.Stats.scaleWeightWithCondition && Find(__instance)?.WeightFloor is float floor)
                __result = Mathf.Lerp(floor, __instance.Stats.weight, __instance.condition);
        }

        [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyAfter(CclContentBackend.PluginGuid)]
        [HarmonyPatch(typeof(Body), nameof(Body.PickUpItem))]
        private static void PositionHeldItem(Body __instance, Item item, int slot)
        {
            if (Find(item)?.HandOffset is Vector2 offset && __instance.slots[slot].isHand && __instance.GetItem(slot) == item)
                item.transform.localPosition = new Vector3(offset.x, offset.y, item.transform.localPosition.z);
        }

        private static void UpdateImage(Image image, Item item, SpriteAnimation clip, float maxSize)
        {
            if (!image) return;
            if (clip == null || !image.enabled)
            {
                if (Inventory.TryGetValue(image, out var previous))
                {
                    previous.Player.Stop(restoreOriginal: false);
                    previous.Item = null;
                }
                return;
            }

            var binding = Inventory.GetValue(image, target => new InventoryAnimation(SpriteAnimationPlayer.Attach(target)));
            if (binding.Item != item || binding.Player.Animation != clip)
            {
                binding.Player.Stop(restoreOriginal: false);
                binding.Item = item;
                binding.Player.Play(clip, unscaledTime: true);
            }
            else binding.Player.RestoreFrame();
            FitImage(image, maxSize);
        }

        private static void FitImage(Image image, float maxSize)
        {
            var size = image.sprite.rect.size * 3f;
            image.rectTransform.sizeDelta = size * Mathf.Min(1f, maxSize / Mathf.Max(size.x, size.y));
        }

        private sealed class InventoryAnimation
        {
            internal readonly SpriteAnimationPlayer Player;
            internal Item Item;
            internal InventoryAnimation(SpriteAnimationPlayer player) => Player = player;
        }

        [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyAfter(CclContentBackend.PluginGuid)]
        [HarmonyPatch(typeof(Item), "Start")]
        private static void WatchWearState(Item __instance)
        {
            var art = Find(__instance);
            if (art?.Worn != null || art?.World != null)
                __instance.gameObject.AddComponent<NativeItemAnimation>().Initialize(art);
        }

        private static readonly ConditionalWeakTable<Wearable, WearPartLayout> WearLayouts =
            new ConditionalWeakTable<Wearable, WearPartLayout>();

        [HarmonyPrefix]
        [HarmonyPatch(typeof(Wearable), "Awake")]
        private static void InitializeEmptyWearParts(Wearable __instance) =>
            __instance.secondaryLimbs ??= Array.Empty<string>();

        [HarmonyPrefix, HarmonyPriority(Priority.Last), HarmonyAfter(CclContentBackend.PluginGuid)]
        [HarmonyPatch(typeof(Wearable), nameof(Wearable.CreateSprites))]
        private static void ApplyDefinitionWearParts(Wearable __instance, Body body)
        {
            var item = __instance.GetComponent<Item>();
            if (!ItemVisuals.TryGetDefinitionParts(item.id, out var changes) && !WearLayouts.TryGetValue(__instance, out _))
                return;
            WearLayouts.GetOrCreateValue(__instance).Configure(__instance, body, changes);
        }

        [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyAfter(CclContentBackend.PluginGuid)]
        [HarmonyPatch(typeof(Wearable), nameof(Wearable.CreateSprites))]
        private static void AnimateWearParts(Wearable __instance)
        {
            if (__instance.TryGetComponent<ItemVisualOverrides>(out var instance)) instance.ApplySprites();
            var item = __instance.GetComponent<Item>();
            var art = Find(item);
            if (art?.PrimarySortOrder is int primary && item.TryGetComponent<SpriteRenderer>(out var worn))
                worn.sortingOrder = primary;
            if (art?.SecondarySortOrder is int absolute)
            {
                foreach (var attachment in __instance.secondaryObjects ?? Array.Empty<GameObject>())
                    if (attachment && attachment.TryGetComponent<SpriteRenderer>(out var sprite))
                        sprite.sortingOrder = absolute;
            }
            else if (art?.SecondarySortOffset is int sorting)
                foreach (var attachment in __instance.secondaryObjects)
                    if (attachment && attachment.TryGetComponent<SpriteRenderer>(out var sprite) &&
                        attachment.transform.parent.TryGetComponent<SpriteRenderer>(out var limb))
                        sprite.sortingOrder = limb.sortingOrder + sorting;
            if (art == null) return;
            foreach (var part in art.Parts)
            {
                if (ItemVisuals.HasDefinitionPart(item.id, part.Key)) continue;
                int index = Array.IndexOf(__instance.secondaryLimbs, part.Key.ToName());
                if (index < 0 || index >= __instance.secondaryObjects.Length || !__instance.secondaryObjects[index] ||
                    !__instance.secondaryObjects[index].TryGetComponent<SpriteRenderer>(out var renderer)) continue;
                SpriteAnimationPlayer.Attach(renderer).Play(part.Value);
            }
        }

        [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyAfter(CclContentBackend.PluginGuid)]
        [HarmonyPatch(typeof(Body), nameof(Body.WearWearable))]
        private static void RefreshAfterWear(Item item) => RefreshInstanceWearable(item);

        [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyAfter(CclContentBackend.PluginGuid)]
        [HarmonyPatch(typeof(Body), nameof(Body.DropWearable))]
        private static void RefreshAfterRemoval(Item item) => RefreshInstanceWearable(item);

        private static void RefreshInstanceWearable(Item item)
        {
            if (!item) return;
            if (item.transform.parent && item.transform.parent.TryGetComponent<Limb>(out var limb) &&
                !item.TryGetComponent<Wearable>(out _) && ItemVisuals.TryGetDefinitionParts(item.id, out _))
                ItemVisuals.RebuildWearParts(item.gameObject.AddComponent<Wearable>(), limb.GetComponentInParent<Body>());
            if (item.transform.parent && item.transform.parent.GetComponent<Limb>() &&
                Find(item)?.PrimarySortOrder is int sorting && item.TryGetComponent<SpriteRenderer>(out var worn))
                worn.sortingOrder = sorting;
            if (ItemVisuals.GetDefinitionWornSprite(item.id)) ItemVisuals.Get(item).ApplySprites();
            else if (item.TryGetComponent<ItemVisualOverrides>(out var visuals)) visuals.ApplySprites();
            if (item.TryGetComponent<NativeItemAnimation>(out var animation)) animation.Refresh();
        }

        private sealed class WearPartLayout
        {
            private string[] _originalLimbs, _writtenLimbs;
            private Sprite[] _originalSprites;

            internal void Configure(Wearable wearable, Body body, IReadOnlyDictionary<VanillaLimb, Sprite> changes)
            {
                // A native or CCL rebuild can supply a new baseline between calls.
                if (_originalLimbs == null || wearable.secondaryLimbs != _writtenLimbs)
                {
                    _originalLimbs = wearable.secondaryLimbs;
                    _originalSprites = wearable.secondaryLimbSprites ?? Array.Empty<Sprite>();
                }
                var sprites = new Dictionary<string, Sprite>(StringComparer.Ordinal);
                for (int i = 0; i < _originalLimbs.Length && i < _originalSprites.Length; i++)
                    if (_originalSprites[i]) sprites[_originalLimbs[i]] = _originalSprites[i];
                if (changes != null)
                    foreach (var change in changes)
                    {
                        string name = change.Key.ToName();
                        if (change.Value && body.LimbByName(name)) sprites[name] = change.Value;
                    }
                wearable.ClearSprites();
                wearable.secondaryLimbs = _writtenLimbs = sprites.Keys.ToArray();
                wearable.secondaryLimbSprites = sprites.Values.ToArray();
                wearable.secondaryObjects = new GameObject[sprites.Count];
            }
        }

        [HarmonyPrefix, HarmonyPriority(Priority.Last), HarmonyAfter(CclContentBackend.PluginGuid)]
        [HarmonyPatch(typeof(WaterContainerItem), "Start")]
        private static void PrepareLiquidMask(WaterContainerItem __instance, out SpriteAnimation __state)
        {
            __state = Find(__instance.GetComponent<Item>())?.LiquidMask;
            if (__state != null && !__instance.fillSprite) __instance.fillSprite = __state.Frames[0].Sprite;
        }

        [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyAfter(CclContentBackend.PluginGuid)]
        [HarmonyPatch(typeof(WaterContainerItem), "Start")]
        private static void AnimateLiquidMask(WaterContainerItem __instance, SpriteAnimation __state)
        {
            if (__state != null && __instance.transform.Find("LiquidFill") is Transform fill &&
                fill.TryGetComponent<SpriteRenderer>(out var renderer))
                SpriteAnimationPlayer.Attach(renderer).Play(__state);
        }
    }

    /// <summary>Tracks the native attachment used by both local equip and Together's remote equip.</summary>
    internal sealed class NativeItemAnimation : MonoBehaviour
    {
        private NativeItemArt _art;
        private SpriteAnimationPlayer _player;
        private SpriteRenderer _renderer;
        private Item _item;

        internal void Initialize(NativeItemArt art)
        {
            _art = art;
            _item = GetComponent<Item>();
            _renderer = GetComponent<SpriteRenderer>();
            _player = SpriteAnimationPlayer.Attach(_renderer);
            Refresh();
        }

        // The game can replace the main sprite during equip, species changes and gun animation.
        private void LateUpdate() => Refresh();

        internal void Refresh()
        {
            bool worn = transform.parent && transform.parent.TryGetComponent<Limb>(out _);
            Sprite replacement = ItemVisuals.GetPrimaryOverride(_item, worn);
            var clip = replacement ? null : worn ? _art.Worn : _art.World;
            if (_player.Animation != clip)
            {
                bool showsOldFrame = _player.Animation != null && _player.FrameIndex >= 0 &&
                    _renderer.sprite == _player.Animation.Frames[_player.FrameIndex].Sprite;
                _player.Stop(showsOldFrame);
                if (clip != null) _player.Play(clip);
            }
            else _player.RestoreFrame();
        }
    }
}
