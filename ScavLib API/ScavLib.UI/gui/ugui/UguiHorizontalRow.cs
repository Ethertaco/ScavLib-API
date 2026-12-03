using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UImage = UnityEngine.UI.Image;

namespace ScavLib.gui.ugui
{
    /// <summary>
    /// Lays out a horizontal row inside UguiBuilder using the local _cursorX.
    /// The builder's vertical cursor advances only when the row ends.
    ///
    /// Create a row with UguiBuilder.BeginHorizontal() and add controls to it.
    /// Call End() or dispose the row to report its height back to the builder.
    ///
    /// Children can use fixed widths, text widths or equal shares of the remaining width.
    /// Use AddSmallButton(label, onClick, fixedWidth) for a fixed width.
    /// Omit the width to size the button from TMP.preferredWidth and padding.
    /// Use AddFlexibleSmallButton(...) to distribute remaining width at End().
    /// </summary>
    public sealed class UguiHorizontalRow : IDisposable
    {
        private readonly RectTransform _rowRect;
        private readonly TMP_FontAsset _font;
        private readonly UguiTheme _theme;
        private readonly Action<float> _commitRowHeight;
        private readonly float _rowWidth;
        private readonly float _rowHeight;

        private float _cursorX;

        // Queue flexible children and place them together when the row ends.
        private readonly List<FlexItem> _flexItems = new List<FlexItem>();
        private bool _ended;

        private struct FlexItem
        {
            public string Label;
            public Action OnClick;
        }

        internal UguiHorizontalRow(
            RectTransform rowRect, float rowWidth, float rowHeight,
            TMP_FontAsset font, UguiTheme theme, Action<float> commitRowHeight)
        {
            _rowRect = rowRect;
            _rowWidth = rowWidth;
            _rowHeight = rowHeight;
            _font = font ?? UguiFontManager.PrimaryFont;
            _theme = theme ?? UguiTheme.Default;
            _commitRowHeight = commitRowHeight;
            _cursorX = 0f;
        }

        /// <summary>Adds a fixed-width small button.</summary>
        public Button AddSmallButton(string label, Action onClick, float fixedWidth)
        {
            float w = Mathf.Max(fixedWidth, _theme.Metrics.SmallButtonMinWidth);
            var btn = BuildButtonAt(label, onClick, _cursorX, w);
            AdvanceCursor(w);
            return btn;
        }

        /// <summary>Adds a small button sized to its text.</summary>
        public Button AddSmallButton(string label, Action onClick)
        {
            float w = MeasureButtonWidth(label);
            var btn = BuildButtonAt(label, onClick, _cursorX, w);
            AdvanceCursor(w);
            return btn;
        }

        /// <summary>
        /// Queues a button that gets an equal share of the remaining width at End().
        /// Use this for rows such as tab headers that need equal-width buttons.
        /// When mixed with fixed or text-sized buttons, flexible buttons share only the remaining space.
        /// </summary>
        public void AddFlexibleSmallButton(string label, Action onClick)
        {
            _flexItems.Add(new FlexItem { Label = label, OnClick = onClick });
        }

        /// <summary>Lays out flexible children and advances the builder by the row height.</summary>
        public void End()
        {
            if (_ended) return;
            _ended = true;

            if (_flexItems.Count > 0)
                LayoutFlexItems();

            _commitRowHeight?.Invoke(_rowHeight);
        }

        public void Dispose() => End();

        // Layout and rendering

        private void LayoutFlexItems()
        {
            float spacing = _theme.Metrics.HorizontalSpacing;
            float remaining = _rowWidth - _cursorX;
            int n = _flexItems.Count;
            if (remaining <= 0f || n <= 0) return;

            float totalSpacing = spacing * (n - 1);
            float each = Mathf.Max((remaining - totalSpacing) / n, _theme.Metrics.SmallButtonMinWidth);

            float x = _cursorX;
            for (int i = 0; i < n; i++)
            {
                BuildButtonAt(_flexItems[i].Label, _flexItems[i].OnClick, x, each);
                x += each + spacing;
            }
        }

        private void AdvanceCursor(float width)
        {
            _cursorX += width + _theme.Metrics.HorizontalSpacing;
        }

        private float MeasureButtonWidth(string label)
        {
            float textW = MeasureTextWidth(label);
            float w = textW + _theme.Metrics.SmallButtonPadding * 2f;
            return Mathf.Max(w, _theme.Metrics.SmallButtonMinWidth);
        }

        private float MeasureTextWidth(string label)
        {
            var f = _font ?? UguiFontManager.PrimaryFont;
            if (f == null || string.IsNullOrEmpty(label))
                return _theme.Metrics.SmallButtonMinWidth;

            // Measure a temporary TMP label so sizing is available before rendering.
            var measureGo = new GameObject("__measure");
            measureGo.hideFlags = HideFlags.HideAndDontSave;
            var tmp = measureGo.AddComponent<TextMeshProUGUI>();
            tmp.font = f;
            tmp.fontSize = _theme.Typography.BodyFontSize;
            tmp.text = label;
            tmp.enableWordWrapping = false;
            float w = tmp.preferredWidth;
            UnityEngine.Object.DestroyImmediate(measureGo);
            return w;
        }

        private Button BuildButtonAt(string label, Action onClick, float x, float width)
        {
            // Anchor the child at the top left and set its horizontal offset and width.
            var go = new GameObject("SmallButton");
            go.layer = LayerMask.NameToLayer("UI");
            go.transform.SetParent(_rowRect, false);

            var rect = go.AddComponent<RectTransform>();
            rect.anchorMin = new Vector2(0f, 0f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 0.5f);
            rect.anchoredPosition = new Vector2(x, 0f);
            rect.sizeDelta = new Vector2(width, 0f); // The anchors stretch the child across the full row height.

            var img = go.AddComponent<UImage>();
            // Use the sliced uiBlockNano sprite when available, with a solid fill and double outline as fallback.
            UguiStyleApplier.ApplyNineSliceOrOutline(go, img, _theme.Sprites.Button, Color.black, _theme);
            img.raycastTarget = true; // Keep raycasts enabled for input blocking and tooltip hits.

            var btn = go.AddComponent<Button>();
            btn.colors = _theme.Palette.ButtonColors;
            btn.targetGraphic = img;
            if (onClick != null) btn.onClick.AddListener(() => onClick());

            // Stretch the centered label within SmallButtonPadding and let raycasts reach the button.
            var textGo = new GameObject("Text");
            textGo.layer = LayerMask.NameToLayer("UI");
            textGo.transform.SetParent(go.transform, false);
            var textRect = textGo.AddComponent<RectTransform>();
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = new Vector2(_theme.Metrics.SmallButtonPadding, 0f);
            textRect.offsetMax = new Vector2(-_theme.Metrics.SmallButtonPadding, 0f);

            var tmp = textGo.AddComponent<TextMeshProUGUI>();
            tmp.text = label;
            tmp.fontSize = _theme.Typography.BodyFontSize;
            tmp.color = _theme.Palette.TextPrimary;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.raycastTarget = false;
            var f = _font ?? UguiFontManager.PrimaryFont;
            if (f != null) tmp.font = f;

            return btn;
        }
    }
}
