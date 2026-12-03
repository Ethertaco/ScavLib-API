using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UImage = UnityEngine.UI.Image;
using UToggle = UnityEngine.UI.Toggle;

namespace ScavLib.gui.ugui
{
    /// <summary>Visual styles for toggle groups that share the same single-selection behavior.</summary>
    public enum UguiToggleGroupStyle
    {
        /// <summary>Shows one checkbox, check mark and label per row.</summary>
        Checkbox,
        /// <summary>Shows an equal-width button for each option and highlights the selection.</summary>
        Buttons,
    }

    /// <summary>
    /// Provides mutually exclusive options in checkbox and button styles.
    /// Both styles share one selected index. Create the group with UguiBuilder.AddToggleGroup.
    ///
    /// Read SelectedIndex or use SetSelected to update the visual state and optionally notify listeners.
    /// </summary>
    public sealed class UguiToggleGroup
    {
        private readonly UguiTheme _theme;
        private readonly TMP_FontAsset _font;
        private readonly UguiToggleGroupStyle _style;
        private readonly Action<int> _onChange;

        // Checkbox mode uses Unity ToggleGroup with a Toggle per row.
        private ToggleGroup _toggleGroup;
        private readonly List<UToggle> _toggles = new List<UToggle>();

        // Button mode uses standard Buttons with custom selection highlights.
        private readonly List<Button> _buttons = new List<Button>();
        // Keep references to the button background Images for immediate repainting.
        // Unity's Button colors refresh its target graphic on state transitions.
        private readonly List<UImage> _buttonImages = new List<UImage>();

        private int _selectedIndex;
        private bool _suppress; // Suppresses onValueChanged while applying SetSelected internally.

        public int SelectedIndex => _selectedIndex;

        internal UguiToggleGroup(
            UguiToggleGroupStyle style, TMP_FontAsset font, UguiTheme theme, Action<int> onChange)
        {
            _style = style;
            _font = font ?? UguiFontManager.PrimaryFont;
            _theme = theme ?? UguiTheme.Default;
            _onChange = onChange;
            _selectedIndex = 0;
        }

        // Create one Toggle per row and add all of them to a shared ToggleGroup.
        internal void BuildCheckbox(
            UguiBuilder builder, RectTransform contentRect,
            IList<string> options, int initialIndex,
            Func<string, float, GameObject> makeRow,
            Func<GameObject, string, GameObject> makeChild)
        {
            _selectedIndex = Mathf.Clamp(initialIndex, 0, Mathf.Max(0, options.Count - 1));

            // Attach the group to the content area and require one active option.
            _toggleGroup = contentRect.gameObject.AddComponent<ToggleGroup>();
            _toggleGroup.allowSwitchOff = false;

            for (int i = 0; i < options.Count; i++)
            {
                int idx = i;
                var go = makeRow("ToggleGroupItem", _theme.Metrics.RowHeight);

                var img = go.AddComponent<UImage>();
                img.color = Color.clear;

                var toggle = go.AddComponent<UToggle>();
                toggle.group = _toggleGroup;
                toggle.isOn = (i == _selectedIndex);

                // Checkbox background
                var boxGo = makeChild(go, "Box");
                var boxRect = boxGo.GetComponent<RectTransform>();
                boxRect.anchorMin = new Vector2(0f, 0.5f);
                boxRect.anchorMax = new Vector2(0f, 0.5f);
                boxRect.pivot = new Vector2(0f, 0.5f);
                boxRect.anchoredPosition = Vector2.zero;
                boxRect.sizeDelta = new Vector2(_theme.Metrics.ToggleBoxSize, _theme.Metrics.ToggleBoxSize);

                var boxImg = boxGo.AddComponent<UImage>();
                UguiStyleApplier.ApplyNineSliceOrOutline(boxGo, boxImg, _theme.Sprites.Box, Color.black, _theme);

                // Check mark
                var checkGo = makeChild(boxGo, "Checkmark");
                var checkRect = checkGo.GetComponent<RectTransform>();
                checkRect.anchorMin = new Vector2(_theme.Metrics.CheckmarkInsetMin, _theme.Metrics.CheckmarkInsetMin);
                checkRect.anchorMax = new Vector2(_theme.Metrics.CheckmarkInsetMax, _theme.Metrics.CheckmarkInsetMax);
                checkRect.offsetMin = Vector2.zero;
                checkRect.offsetMax = Vector2.zero;
                var checkImg = checkGo.AddComponent<UImage>();
                var checkSprite = ResourceLookupCache.FindSpriteAny(_theme.Sprites.Check);
                if (checkSprite != null) checkImg.sprite = checkSprite;
                checkImg.color = Color.white;

                toggle.graphic = checkImg;
                toggle.targetGraphic = boxImg;

                // Option label
                var textGo = makeChild(go, "Label");
                var textRect = textGo.GetComponent<RectTransform>();
                textRect.anchorMin = Vector2.zero;
                textRect.anchorMax = Vector2.one;
                textRect.offsetMin = new Vector2(_theme.Metrics.ToggleLabelIndent, 0f);
                textRect.offsetMax = Vector2.zero;

                var tmp = textGo.AddComponent<TextMeshProUGUI>();
                tmp.text = options[i];
                tmp.fontSize = _theme.Typography.BodyFontSize;
                tmp.color = _theme.Palette.TextPrimary;
                tmp.alignment = TextAlignmentOptions.MidlineLeft;
                tmp.raycastTarget = false;
                if (_font != null) tmp.font = _font;

                toggle.onValueChanged.AddListener(on =>
                {
                    if (_suppress) return;
                    if (on)
                    {
                        _selectedIndex = idx;
                        _onChange?.Invoke(_selectedIndex);
                    }
                });

                _toggles.Add(toggle);
            }
        }

        // Create equal-width buttons and apply the selected highlight directly.
        internal void BuildButtons(
            UguiBuilder builder, RectTransform contentRect,
            IList<string> options, int initialIndex,
            Func<string, float, GameObject> makeRow,
            Func<GameObject, string, GameObject> makeChild)
        {
            _selectedIndex = Mathf.Clamp(initialIndex, 0, Mathf.Max(0, options.Count - 1));

            var rowGo = makeRow("ToggleGroupButtons", _theme.Metrics.ToggleGroupButtonHeight);
            var hlg = rowGo.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = _theme.Metrics.HorizontalSpacing;
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = true;   // Give every button an equal share of the row.
            hlg.childForceExpandHeight = true;

            for (int i = 0; i < options.Count; i++)
            {
                int idx = i;
                var go = makeChild(rowGo, "Btn");
                var le = go.AddComponent<LayoutElement>();
                le.flexibleWidth = 1f; // Stretch each button to fill its share.
                le.preferredHeight = _theme.Metrics.ToggleGroupButtonHeight;

                var img = go.AddComponent<UImage>();
                UguiStyleApplier.ApplyNineSliceOrOutline(go, img, _theme.Sprites.Button, Color.black, _theme);
                img.raycastTarget = true;

                var btn = go.AddComponent<Button>();
                btn.targetGraphic = img;
                // Use explicit Button colors so the default color multiplier cannot tint the highlight.
                // Keep the same color on transitions while selection owns the background.
                // RefreshButtonHighlight applies selection state directly.
                // The background Image is the highlight target.
                btn.colors = _theme.Palette.ButtonColors;
                btn.onClick.AddListener(() =>
                {
                    SetSelected(idx, notify: true);
                });

                var textGo = makeChild(go, "Text");
                var textRect = textGo.GetComponent<RectTransform>();
                textRect.anchorMin = Vector2.zero;
                textRect.anchorMax = Vector2.one;
                textRect.offsetMin = new Vector2(_theme.Metrics.SmallButtonPadding, 0f);
                textRect.offsetMax = new Vector2(-_theme.Metrics.SmallButtonPadding, 0f);

                var tmp = textGo.AddComponent<TextMeshProUGUI>();
                tmp.text = options[i];
                tmp.fontSize = _theme.Typography.BodyFontSize;
                tmp.color = _theme.Palette.TextPrimary;
                tmp.alignment = TextAlignmentOptions.Center;
                tmp.enableWordWrapping = false;
                tmp.overflowMode = TextOverflowModes.Ellipsis;
                tmp.raycastTarget = false;
                if (_font != null) tmp.font = _font;

                _buttons.Add(btn);
                _buttonImages.Add(img); // Keep the background Image for later selection refreshes.
            }

            RefreshButtonHighlight();
        }


        // Programmatic selection
        /// <summary>Selects an option by index, refreshes its visuals and optionally notifies listeners.</summary>
        public void SetSelected(int index, bool notify = true)
        {
            int clamped = Mathf.Clamp(index, 0, Mathf.Max(0, Count - 1));
            if (Count == 0) return;
            bool changed = clamped != _selectedIndex;
            _selectedIndex = clamped;

            if (_style == UguiToggleGroupStyle.Checkbox)
            {
                _suppress = true;
                for (int i = 0; i < _toggles.Count; i++)
                    if (_toggles[i] != null) _toggles[i].isOn = (i == _selectedIndex);
                _suppress = false;
            }
            else
            {
                RefreshButtonHighlight();
            }

            if (notify && changed) _onChange?.Invoke(_selectedIndex);
        }

        private int Count =>
            _style == UguiToggleGroupStyle.Checkbox ? _toggles.Count : _buttons.Count;

        private void RefreshButtonHighlight()
        {
            // Update the background Image directly for immediate selection feedback.
            // Changing Button.colors alone leaves the current targetGraphic color in place
            // until the next pointer state transition, such as hover, press or exit.
            // Updating Image.color makes the selected option visible immediately.
            var normalColor = _theme.Palette.ButtonColors.normalColor;
            var selectedColor = _theme.Palette.ToggleSelectedTint;

            for (int i = 0; i < _buttonImages.Count; i++)
            {
                var img = _buttonImages[i];
                if (img == null) continue;
                img.color = (i == _selectedIndex) ? selectedColor : normalColor;
            }
        }
    }
}
