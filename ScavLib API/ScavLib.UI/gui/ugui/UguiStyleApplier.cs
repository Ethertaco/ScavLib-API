using UnityEngine;
using UnityEngine.UI;
using UImage = UnityEngine.UI.Image;

namespace ScavLib.gui.ugui
{
    /// <summary>
    /// Applies the theme's nine-slice or outline style to a Unity Image.
    /// The style logic is shared by builders without taking part in layout.
    /// </summary>
    internal static class UguiStyleApplier
    {
        /// <summary>
        /// Returns true when a nine-slice sprite is available.
        /// Otherwise applies a solid fill with two outlines and returns false.
        /// </summary>
        public static bool ApplyNineSliceOrOutline(GameObject go, UImage img, string[] spriteHints,
            Color fallbackColor, UguiTheme theme, Color? outlineColor = null)
        {
            var sprite = ResourceLookupCache.FindSpriteAny(spriteHints);
            if (sprite != null)
            {
                img.sprite = sprite;
                img.type = UImage.Type.Sliced;
                img.color = Color.white;
                return true;
            }

            img.color = fallbackColor;
            var oc = outlineColor ?? Color.white;
            var ol1 = go.AddComponent<Outline>();
            ol1.effectColor = oc;
            ol1.effectDistance = theme.Fallback.OutlineDistanceOuter;
            var ol2 = go.AddComponent<Outline>();
            ol2.effectColor = oc;
            ol2.effectDistance = theme.Fallback.OutlineDistanceInner;
            return false;
        }
    }
}
