using System.Collections.Generic;
using System.Linq;
using ScavLib.assets;
using UnityEngine;

namespace ScavLib.item
{
    internal sealed class NativeItemArt
    {
        internal SpriteAnimation Icon, World, Worn, LiquidMask;
        internal Vector2? IconSize, HandOffset;
        internal float? IconScale, WeightFloor;
        internal int? SecondarySortOffset;
        internal int? PrimarySortOrder, SecondarySortOrder;
        internal Dictionary<VanillaLimb, SpriteAnimation> Parts = new Dictionary<VanillaLimb, SpriteAnimation>();

        internal NativeItemArt Snapshot() => new NativeItemArt
        {
            Icon = Icon, World = World, Worn = Worn, LiquidMask = LiquidMask,
            IconSize = IconSize, HandOffset = HandOffset, IconScale = IconScale, WeightFloor = WeightFloor,
            SecondarySortOffset = SecondarySortOffset,
            PrimarySortOrder = PrimarySortOrder, SecondarySortOrder = SecondarySortOrder,
            Parts = new Dictionary<VanillaLimb, SpriteAnimation>(Parts)
        };

        internal IEnumerable<(string Path, string Message)> Validate(GameObject prefab, bool wearable)
        {
            if ((Worn != null || Parts.Count != 0) && !wearable)
                yield return ("animations.wearable", "Choose a wearable item for worn animations.");
            if (LiquidMask != null && (!prefab || !prefab.GetComponent<WaterContainerItem>()))
                yield return ("animations.liquidMask", "Choose an item with a native liquid container.");
            if (IconSize is Vector2 size && (!Finite(size) || size.x <= 0f || size.y <= 0f))
                yield return ("visuals.iconSize", "Set a positive finite width and height.");
            if (IconScale is float scale && !(scale > 0f && scale <= float.MaxValue))
                yield return ("visuals.iconScale", "Set a positive finite scale.");
            if (HandOffset is Vector2 offset && !Finite(offset))
                yield return ("visuals.handOffset", "Set a finite hand offset.");
            if (WeightFloor is float floor && !(floor >= 0f && floor <= float.MaxValue))
                yield return ("visuals.minimumWeight", "Set a finite nonnegative condition weight floor.");
            if (SecondarySortOffset.HasValue && !wearable)
                yield return ("visuals.secondarySortOffset", "Choose a wearable item.");
            if ((PrimarySortOrder.HasValue || SecondarySortOrder.HasValue) && !wearable)
                yield return ("visuals.wornSortOrder", "Choose a wearable item.");

            foreach (var entry in Clips())
                if (entry.Clip.Frames.Any(frame => !frame.Sprite))
                    yield return (entry.Path, "Replace the animation frame whose sprite is unavailable.");
        }

        private static bool Finite(Vector2 value) => Mathf.Abs(value.x) <= float.MaxValue && Mathf.Abs(value.y) <= float.MaxValue;

        private IEnumerable<(string Path, SpriteAnimation Clip)> Clips()
        {
            if (Icon != null) yield return ("animations.icon", Icon);
            if (World != null) yield return ("animations.world", World);
            if (Worn != null) yield return ("animations.wearable", Worn);
            if (LiquidMask != null) yield return ("animations.liquidMask", LiquidMask);
            foreach (var part in Parts)
                yield return ($"animations.wornParts.{part.Key}", part.Value);
        }
    }
}
