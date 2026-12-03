using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using ScavLib.gui.layout;
using UnityEngine.UI;
using UImage = UnityEngine.UI.Image;

namespace ScavLib.gui.ugui
{
    // Shared overlay
    // Tooltips and dropdowns share an overlay under UguiHost.UiRoot.
    // Keep it as the last sibling so it renders above all windows.
    /// <summary>Hosts dropdowns and tooltips in a shared uGUI layer above mod windows.</summary>
    public static class UguiOverlayLayer
    {
        private static bool _initialized;
        private static RectTransform _overlayRoot;
        private static UguiOverlayDriver _driver;
        private static UguiTooltipOverlay _tooltip;

        /// <summary>Gets the open dropdown, or null when all dropdowns are closed.</summary>
        internal static UguiDropdown OpenDropdown;

        /// <summary>Gets the full-screen root that holds all tooltip and dropdown panels.</summary>
        public static RectTransform OverlayRoot
        {
            get
            {
                EnsureInitialized();
                return _overlayRoot;
            }
        }

        /// <summary>Gets the shared tooltip, creating it on first access.</summary>
        internal static UguiTooltipOverlay Tooltip
        {
            get
            {
                EnsureInitialized();
                return _tooltip;
            }
        }

        /// <summary>
        /// Initializes the overlay once. UguiHost can call this when its UI root is ready.
        /// Accessing OverlayRoot or Tooltip will also initialize it when necessary.
        /// </summary>
        public static void EnsureInitialized()
        {
            // Unity's null check detects a destroyed object and allows reconstruction.
            if (_initialized && _overlayRoot != null && _driver != null) return;

            var host = UguiHost.Instance;
            if (host == null || host.UiRoot == null)
            {
                // Retry on the next access if the host is still starting.
                return;
            }

            if (_overlayRoot == null)
            {
                var go = new GameObject("ScavLibUgui_OverlayLayer");
                go.layer = LayerMask.NameToLayer("UI");
                _overlayRoot = go.AddComponent<RectTransform>();
                _overlayRoot.SetParent(host.UiRoot, false);
                _overlayRoot.anchorMin = Vector2.zero;
                _overlayRoot.anchorMax = Vector2.one;
                _overlayRoot.offsetMin = Vector2.zero;
                _overlayRoot.offsetMax = Vector2.zero;
                _overlayRoot.localScale = Vector3.one;
                _overlayRoot.SetAsLastSibling();
            }

            if (_driver == null)
            {
                _driver = _overlayRoot.gameObject.AddComponent<UguiOverlayDriver>();
            }

            if (_tooltip == null)
            {
                _tooltip = new UguiTooltipOverlay(_overlayRoot, UguiTheme.Default);
            }

            _initialized = true;

            ScavLibPlugin.Log.LogInfo("[ScavLib.Ugui.OverlayLayer] Initialized.");
        }

        /// <summary>Moves the overlay to the last sibling so it stays above new windows.</summary>
        internal static void BringToFront()
        {
            if (_overlayRoot != null) _overlayRoot.SetAsLastSibling();
        }

        /// <summary>Closes the open dropdown, if any.</summary>
        internal static void CloseOpenDropdown()
        {
            if (OpenDropdown != null)
            {
                OpenDropdown.Collapse();
                OpenDropdown = null;
            }
        }

        /// <summary>Records the open dropdown and closes the previous one.</summary>
        internal static void RegisterOpenDropdown(UguiDropdown dd)
        {
            if (OpenDropdown != null && OpenDropdown != dd)
                OpenDropdown.Collapse();
            OpenDropdown = dd;
            BringToFront();
        }
    }

    // Share a single raycast per frame between tooltips and dropdowns.
    internal sealed class UguiOverlayDriver : MonoBehaviour
    {
        private static readonly List<RaycastResult> _empty = new List<RaycastResult>();

        private void LateUpdate()
        {
            // Raise the overlay so objects inserted under UiRoot cannot cover it.
            UguiOverlayLayer.BringToFront();

            // Close dropdowns and hide tooltips while the console takes input.
            if (ConsoleScript.instance != null && ConsoleScript.instance.active)
            {
                UguiOverlayLayer.CloseOpenDropdown();
                UguiOverlayLayer.Tooltip?.HideImmediate();
                return;
            }

            List<RaycastResult> casts;
            try
            {
                casts = UIUtil.GetEventSystemRaycastResults();
            }
            catch
            {
                casts = _empty;
            }

            // Close a dropdown if the click lands outside its panel.
            var open = UguiOverlayLayer.OpenDropdown;
            if (open != null && !open.UsesHand)
                open.HandleOutsideClick(casts);

            // Find a hovered control with a ScavLib tooltip marker.
            var hand = UiLayoutHand.Active;
            if (hand != null) UguiOverlayLayer.Tooltip?.Tick(hand.Hits, hand.Position);
            else UguiOverlayLayer.Tooltip?.Tick(casts);
        }
    }

    // Store the tooltip data in a ScavLib-specific marker.
    // The marker does not attach the vanilla UITooltip component.
    // The game's tooltip search therefore skips ScavLib's hover text.
    // This prevents duplicate tooltips.
    public sealed class UguiTooltipMarker : MonoBehaviour
    {
        public string TipName;
        public string TipDesc;
    }

    // Position the tooltip panel and its two text rows at the pointer.
    internal sealed class UguiTooltipOverlay
    {
        private readonly UguiTheme _theme;
        private readonly RectTransform _overlayRoot;

        private GameObject _panelGo;
        private RectTransform _panelRect;
        private TextMeshProUGUI _nameTmp;
        private TextMeshProUGUI _descTmp;
        private bool _built;

        public UguiTooltipOverlay(RectTransform overlayRoot, UguiTheme theme)
        {
            _overlayRoot = overlayRoot;
            _theme = theme ?? UguiTheme.Default;
        }

        private void EnsureBuilt()
        {
            if (_built && _panelGo != null) return;

            var m = _theme.Metrics;

            _panelGo = new GameObject("Tooltip");
            _panelGo.layer = LayerMask.NameToLayer("UI");
            _panelGo.transform.SetParent(_overlayRoot, false);

            _panelRect = _panelGo.AddComponent<RectTransform>();
            // Use center anchors to match the local origin of overlayRoot.
            // ScreenPointToLocalPointInRectangle uses that origin for the pointer.
            // Keep the top-left pivot so the pointer offset positions that corner.
            _panelRect.anchorMin = new Vector2(0.5f, 0.5f);
            _panelRect.anchorMax = new Vector2(0.5f, 0.5f);
            _panelRect.pivot = new Vector2(0f, 1f);

            var bg = _panelGo.AddComponent<UImage>();
            UguiStyleApplier.ApplyNineSliceOrOutline(_panelGo, bg, _theme.Sprites.Panel,
                _theme.Palette.TooltipBg, _theme);
            if (bg.sprite != null) bg.color = _theme.Palette.TooltipBg;
            bg.raycastTarget = false; // Let pointer raycasts pass through the tooltip.

            // Stack the bold name above the description and fit the panel height to the text.
            var vlg = _panelGo.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(
                (int)m.TooltipPadding, (int)m.TooltipPadding,
                (int)m.TooltipPadding, (int)m.TooltipPadding);
            vlg.spacing = 2f;
            vlg.childAlignment = TextAnchor.UpperLeft;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = false;
            vlg.childForceExpandHeight = false;

            var fitter = _panelGo.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            _nameTmp = MakeText("Name", _theme.Typography.BodyFontSize, FontStyles.Bold);
            _descTmp = MakeText("Desc", _theme.Typography.SliderLabelFontSize, FontStyles.Normal);

            _panelGo.SetActive(false);
            _built = true;
        }


        private TextMeshProUGUI MakeText(string name, float fontSize, FontStyles style)
        {
            var go = new GameObject(name);
            go.layer = LayerMask.NameToLayer("UI");
            go.transform.SetParent(_panelGo.transform, false);
            go.AddComponent<RectTransform>();

            var tmp = go.AddComponent<TextMeshProUGUI>();
            tmp.fontSize = fontSize;
            tmp.color = _theme.Palette.TextPrimary;
            tmp.alignment = TextAlignmentOptions.TopLeft;
            tmp.fontStyle = style;
            tmp.enableWordWrapping = true;
            tmp.raycastTarget = false;

            var le = go.AddComponent<LayoutElement>();
            le.preferredWidth = -1f;
            le.flexibleWidth = 0f;
            // Wrap text when it reaches the maximum width.
            tmp.rectTransform.sizeDelta = new Vector2(
                _theme.Metrics.TooltipMaxWidth - _theme.Metrics.TooltipPadding * 2f, 0f);

            var f = UguiFontManager.PrimaryFont;
            if (f != null) tmp.font = f;
            return tmp;
        }

        /// <summary>Shows a tooltip for the first raycast hit with a tooltip marker.</summary>
        public void Tick(List<RaycastResult> casts, Vector2? cursor = null)
        {
            EnsureBuilt();

            string tipName = null;
            string tipDesc = null;

            // Read hover text from the UguiTooltipMarker.
            // UIUtil.GetUITooltip scans for the game's UITooltip components.
            // Keeping a separate marker prevents duplicate hover text.
            if (casts != null)
            {
                for (int i = 0; i < casts.Count; i++)
                {
                    var go = casts[i].gameObject;
                    if (go == null) continue;
                    var marker = go.GetComponentInParent<UguiTooltipMarker>();
                    if (marker == null) continue;
                    if (!string.IsNullOrEmpty(marker.TipName) || !string.IsNullOrEmpty(marker.TipDesc))
                    {
                        tipName = marker.TipName;
                        tipDesc = marker.TipDesc;
                        break;
                    }
                }
            }

            if (string.IsNullOrEmpty(tipName) && string.IsNullOrEmpty(tipDesc))
            {
                if (_panelGo.activeSelf) _panelGo.SetActive(false);
                return;
            }

            // Hide text rows with no content.
            bool hasName = !string.IsNullOrEmpty(tipName);
            bool hasDesc = !string.IsNullOrEmpty(tipDesc);
            _nameTmp.gameObject.SetActive(hasName);
            _descTmp.gameObject.SetActive(hasDesc);
            if (hasName) _nameTmp.text = tipName;
            if (hasDesc) _descTmp.text = tipDesc;

            if (!_panelGo.activeSelf) _panelGo.SetActive(true);
            _panelRect.SetAsLastSibling(); // Keep tooltips above dropdown panels.

            FollowCursor(cursor ?? (Vector2)Input.mousePosition);
        }

        private void FollowCursor(Vector2 cursor)
        {
            var m = _theme.Metrics;
            Vector2 local;
            // Pass a null camera for a ScreenSpaceOverlay canvas.
            // The returned local origin matches the center pivot and panel anchors.
            // Use the local point directly as anchoredPosition.
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    _overlayRoot, cursor, null, out local))
                return;

            // Offset the tooltip down and to the right of the pointer.
            local += m.TooltipCursorOffset;

            // Clamp the panel within the overlay rectangle.
            // Bounds extend half the width and height in each direction from the center.
            var size = _panelRect.rect.size;
            float halfW = _overlayRoot.rect.width * 0.5f;
            float halfH = _overlayRoot.rect.height * 0.5f;

            // Flip left if the panel would cross the right edge.
            if (local.x + size.x > halfW)
                local.x = local.x - size.x - m.TooltipCursorOffset.x * 2f;
            // Flip up if the panel would cross the bottom edge.
            if (local.y - size.y < -halfH)
                local.y = local.y + size.y - m.TooltipCursorOffset.y * 2f;

            _panelRect.anchoredPosition = local;
        }


        public void HideImmediate()
        {
            if (_built && _panelGo != null && _panelGo.activeSelf)
                _panelGo.SetActive(false);
        }
    }

    // The button shows the selected label and arrow. The overlay holds the options panel.
    public sealed class UguiDropdown
    {
        private readonly UguiTheme _theme;
        private readonly TMP_FontAsset _font;
        private readonly RectTransform _bodyRect;
        private readonly TextMeshProUGUI _labelTmp;
        private readonly List<string> _options;
        private readonly Action<int> _onChange;
        private RectTransform _localPopupRoot;
        internal bool UsesHand { get; private set; }

        internal void UseLocalPopup(RectTransform root, bool hand)
        {
            _localPopupRoot = root;
            UsesHand = hand;
        }

        internal bool BelongsTo(RectTransform root) => root && _bodyRect && _bodyRect.IsChildOf(root);

        private GameObject _panelGo;
        private RectTransform _panelRect;
        private readonly List<Button> _optionButtons = new List<Button>();
        private readonly List<UImage> _optionImages = new List<UImage>();
        private readonly List<Transform> _optionBorderRoots = new List<Transform>();

        private int _index;
        public int Index => _index;
        public string SelectedText =>
            (_index >= 0 && _index < _options.Count) ? _options[_index] : "";

        // Use a black fill and white border and text. Dim the border on hover.
        private static readonly Color PanelBg = new Color(0f, 0f, 0f, 0.92f);
        private static readonly Color OptionBg = new Color(0f, 0f, 0f, 0.92f);
        private static readonly Color BorderNormal = Color.white;
        private static readonly Color BorderHover = new Color(0.45f, 0.45f, 0.45f, 1f);
        private static readonly Color BorderSelected = new Color(0.75f, 0.75f, 0.75f, 1f);

        internal UguiDropdown(
            RectTransform bodyRect, TextMeshProUGUI labelTmp,
            List<string> options, int initialIndex,
            TMP_FontAsset font, UguiTheme theme, Action<int> onChange)
        {
            _bodyRect = bodyRect;
            _labelTmp = labelTmp;
            _options = options ?? new List<string>();
            _font = font ?? UguiFontManager.PrimaryFont;
            _theme = theme ?? UguiTheme.Default;
            _onChange = onChange;

            _index = Mathf.Clamp(initialIndex, 0, Mathf.Max(0, _options.Count - 1));
            RefreshLabel();
        }

        private void RefreshLabel()
        {
            if (_labelTmp != null)
                _labelTmp.text = SelectedText;
        }

        public void SetIndex(int index, bool notify = true)
        {
            int clamped = Mathf.Clamp(index, 0, Mathf.Max(0, _options.Count - 1));
            if (clamped == _index) { RefreshLabel(); return; }
            _index = clamped;
            RefreshLabel();
            RefreshOptionVisuals(-1);
            if (notify) _onChange?.Invoke(_index);
        }

        internal void ToggleExpand()
        {
            if (_panelGo != null && _panelGo.activeSelf)
                UguiOverlayLayer.CloseOpenDropdown();
            else
                Expand();
        }

        private void Expand()
        {
            UguiOverlayLayer.EnsureInitialized();
            if (PopupRoot == null)
            {
                ScavLibPlugin.Log.LogWarning(
                    "[ScavLib.Ugui.Dropdown] Expand aborted — OverlayRoot not ready.");
                return;
            }

            UguiOverlayLayer.RegisterOpenDropdown(this);

            EnsurePanelBuilt();
            if (_panelGo == null) return;

            _panelGo.SetActive(true);
            _panelRect.SetAsLastSibling();
            PositionPanelUnderBody();
        }

        internal void Collapse()
        {
            if (_panelGo != null && _panelGo.activeSelf)
                _panelGo.SetActive(false);
        }

        private RectTransform PopupRoot => _localPopupRoot ? _localPopupRoot : UguiOverlayLayer.OverlayRoot;

        private void EnsurePanelBuilt()
        {
            if (_panelGo != null) return;

            var overlay = PopupRoot;
            if (overlay == null) return;

            _panelGo = new GameObject("DropdownPanel", typeof(RectTransform));
            _panelGo.layer = LayerMask.NameToLayer("UI");
            _panelGo.transform.SetParent(overlay, false);
            if (_localPopupRoot) _panelGo.AddComponent<LayoutElement>().ignoreLayout = true;

            _panelRect = (RectTransform)_panelGo.transform;
            // Anchor the panel to the bottom-left corner of the full-screen overlay.
            // Read the button's screen position directly to locate the panel.
            // A single conversion keeps the offset consistent.
            _panelRect.anchorMin = Vector2.zero;
            _panelRect.anchorMax = Vector2.zero;
            _panelRect.pivot = new Vector2(0f, 1f); // Use the top-left pivot so the panel extends downward.
            _panelRect.localScale = Vector3.one;

            var bg = _panelGo.AddComponent<UImage>();
            bg.sprite = null;
            bg.color = PanelBg;
            bg.raycastTarget = true;

            BuildBorderFrame(_panelGo, BorderNormal, 1f);

            var vlg = _panelGo.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(2, 2, 2, 2);
            vlg.spacing = 0f;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var fitter = _panelGo.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;

            _optionButtons.Clear();
            _optionImages.Clear();
            _optionBorderRoots.Clear();

            for (int i = 0; i < _options.Count; i++)
            {
                int idx = i;
                BuildOptionRow(idx, _options[i], () =>
                {
                    SetIndex(idx, notify: true);
                    UguiOverlayLayer.CloseOpenDropdown();
                });
            }

            RefreshOptionVisuals(-1);
        }

        private void BuildOptionRow(int index, string label, Action onClick)
        {
            var m = _theme.Metrics;

            var go = new GameObject("Option");
            go.layer = LayerMask.NameToLayer("UI");
            go.transform.SetParent(_panelGo.transform, false);
            go.AddComponent<RectTransform>();

            var le = go.AddComponent<LayoutElement>();
            le.preferredHeight = m.DropdownRowHeight;
            le.flexibleHeight = 0f;

            var img = go.AddComponent<UImage>();
            img.sprite = null;
            img.color = OptionBg;
            img.raycastTarget = true;

            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            // Use one color in all Button states.
            // RefreshOptionVisuals supplies the visible state changes.
            var colors = ColorBlock.defaultColorBlock;
            colors.normalColor = OptionBg;
            colors.highlightedColor = OptionBg;
            colors.pressedColor = OptionBg;
            colors.selectedColor = OptionBg;
            colors.colorMultiplier = 1f;
            btn.colors = colors;
            if (onClick != null) btn.onClick.AddListener(() => onClick());

            var borderRoot = BuildBorderFrame(go, BorderNormal, 1f);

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
            tmp.color = Color.white;
            tmp.alignment = TextAlignmentOptions.MidlineLeft;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            tmp.raycastTarget = false;
            if (_font != null) tmp.font = _font;

            int idx = index;
            var trigger = go.AddComponent<UnityEngine.EventSystems.EventTrigger>();
            void Add(UnityEngine.EventSystems.EventTriggerType t,
                     UnityEngine.Events.UnityAction<UnityEngine.EventSystems.BaseEventData> cb)
            {
                var e = new UnityEngine.EventSystems.EventTrigger.Entry { eventID = t };
                e.callback.AddListener(cb);
                trigger.triggers.Add(e);
            }
            Add(UnityEngine.EventSystems.EventTriggerType.PointerEnter,
                _ => RefreshOptionVisuals(idx));
            Add(UnityEngine.EventSystems.EventTriggerType.PointerExit,
                _ => RefreshOptionVisuals(-1));

            _optionButtons.Add(btn);
            _optionImages.Add(img);
            _optionBorderRoots.Add(borderRoot);
        }

        /// <summary>Creates a border from four one-pixel strips inside the parent and returns its root.</summary>
        private Transform BuildBorderFrame(GameObject parent, Color color, float thickness)
        {
            var frameGo = new GameObject("Border");
            frameGo.layer = LayerMask.NameToLayer("UI");
            frameGo.transform.SetParent(parent.transform, false);

            var fr = frameGo.AddComponent<RectTransform>();
            fr.anchorMin = Vector2.zero;
            fr.anchorMax = Vector2.one;
            fr.offsetMin = Vector2.zero;
            fr.offsetMax = Vector2.zero;

            MakeEdge(frameGo, "Top", new Vector2(0f, 1f), new Vector2(1f, 1f),
                     new Vector2(0f, -thickness), Vector2.zero, color);
            MakeEdge(frameGo, "Bottom", new Vector2(0f, 0f), new Vector2(1f, 0f),
                     Vector2.zero, new Vector2(0f, thickness), color);
            MakeEdge(frameGo, "Left", new Vector2(0f, 0f), new Vector2(0f, 1f),
                     Vector2.zero, new Vector2(thickness, 0f), color);
            MakeEdge(frameGo, "Right", new Vector2(1f, 0f), new Vector2(1f, 1f),
                     new Vector2(-thickness, 0f), Vector2.zero, color);

            return frameGo.transform;
        }

        private static void MakeEdge(GameObject parent, string name,
            Vector2 anchorMin, Vector2 anchorMax,
            Vector2 offsetMin, Vector2 offsetMax, Color color)
        {
            var go = new GameObject(name);
            go.layer = LayerMask.NameToLayer("UI");
            go.transform.SetParent(parent.transform, false);
            var rect = go.AddComponent<RectTransform>();
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = offsetMin;
            rect.offsetMax = offsetMax;
            var img = go.AddComponent<UImage>();
            img.sprite = null;
            img.color = color;
            img.raycastTarget = false;
        }

        private void RefreshOptionVisuals(int hoverIndex)
        {
            for (int i = 0; i < _optionBorderRoots.Count; i++)
            {
                var frame = _optionBorderRoots[i];
                if (frame == null) continue;
                Color c;
                if (i == _index) c = BorderSelected;
                else if (i == hoverIndex) c = BorderHover;
                else c = BorderNormal;

                for (int k = 0; k < frame.childCount; k++)
                {
                    var edgeImg = frame.GetChild(k).GetComponent<UImage>();
                    if (edgeImg != null) edgeImg.color = c;
                }
            }
        }

        // Position the dropdown using screen pixels.
        /// <summary>
        /// Places the panel below the dropdown button.
        ///
        /// The button and overlay both use ScreenSpaceOverlay.
        /// WorldToScreenPoint and InverseTransformPoint can offset the resulting position
        /// when CanvasScaler scales the canvas with the screen.
        /// GetWorldCorners also needs layout to be current
        /// before the button's bounds can be used.
        ///
        /// The overlay's transform coordinates correspond to screen pixels.
        /// The button rectangle provides its screen bounds regardless of its pivot.
        /// Use those bounds to locate the panel relative to the button.
        /// Convert the result once with ScreenPointToLocalPointInRectangle.
        /// This keeps placement aligned with CanvasScaler.
        /// </summary>
        private void PositionPanelUnderBody()
        {
            var overlay = PopupRoot;
            if (overlay == null || _bodyRect == null || _panelRect == null) return;

            RebuildLayoutUpwards(_bodyRect);

            if (_localPopupRoot)
            {
                var bounds = new Vector3[4];
                _bodyRect.GetWorldCorners(bounds);
                Vector2 bottom = overlay.InverseTransformPoint(bounds[0]);
                Vector2 top = overlay.InverseTransformPoint(bounds[1]);
                Vector2 right = overlay.InverseTransformPoint(bounds[3]);
                _panelRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, right.x - bottom.x);
                LayoutRebuilder.ForceRebuildLayoutImmediate(_panelRect);
                float height = _panelRect.rect.height;
                float y = bottom.y - height < overlay.rect.yMin ? top.y + height : bottom.y;
                _panelRect.anchoredPosition = new Vector2(bottom.x - overlay.rect.xMin, y - overlay.rect.yMin);
                return;
            }

            // Read the button bounds in screen pixels on the overlay canvas.
            // The transform position gives the button's pivot.
            // GetWorldCorners supplies the corners instead,
            // so placement works with any button pivot.
            Vector3[] corners = new Vector3[4];
            _bodyRect.GetWorldCorners(corners);
            // Under ScreenSpaceOverlay the corner coordinates are screen pixels.
            Vector2 screenBL = new Vector2(corners[0].x, corners[0].y); // Bottom left.
            Vector2 screenTL = new Vector2(corners[1].x, corners[1].y); // Top left.
            Vector2 screenTR = new Vector2(corners[2].x, corners[2].y); // Top right.

            // Retry after layout if all corner coordinates are zero.
            if (screenBL == Vector2.zero && screenTR == Vector2.zero)
            {
                ScavLibPlugin.Log.LogWarning(
                    "[ScavLib.Ugui.Dropdown] Body screen corners are zero — " +
                    "deferring panel position to next frame.");
                var driver = overlay.GetComponent<UguiOverlayDriver>();
                if (driver != null) driver.StartCoroutine(DeferredPosition());
                return;
            }

            // Convert screen pixels to overlay-local coordinates with a null camera.
            // The overlay stretches across the whole screen.
            // The returned local position is relative to the overlay center.
            Vector2 localBL, localTL, localTR;
            RectTransformUtility.ScreenPointToLocalPointInRectangle(
                overlay, screenBL, null, out localBL);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(
                overlay, screenTL, null, out localTL);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(
                overlay, screenTR, null, out localTR);

            float panelWidth = Mathf.Abs(localTR.x - localBL.x);
            if (panelWidth < 1f) panelWidth = 120f;

            // The panel anchors are at the overlay's bottom-left corner.
            // anchoredPosition places the panel's top-left pivot relative to that anchor.
            // The screen conversion uses the overlay center as its origin.
            // Shift the returned position by half the width and height
            // to express it relative to the bottom-left anchor.
            float halfW = overlay.rect.width * 0.5f;
            float halfH = overlay.rect.height * 0.5f;

            Vector2 anchoredBL = new Vector2(localBL.x + halfW, localBL.y + halfH);
            Vector2 anchoredTL = new Vector2(localTL.x + halfW, localTL.y + halfH);

            _panelRect.sizeDelta = new Vector2(panelWidth, _panelRect.sizeDelta.y);
            // The top-left pivot lets the panel extend downward.
            // Align that pivot with the button's bottom-left corner.
            _panelRect.anchoredPosition = anchoredBL;

            // Update layout before checking whether the panel fits on screen.
            LayoutRebuilder.ForceRebuildLayoutImmediate(_panelRect);
            float panelHeight = _panelRect.rect.height;

            // When there is no room below, align the panel's bottom edge with the button's top edge.
            if (anchoredBL.y - panelHeight < 0f)
            {
                _panelRect.anchoredPosition = new Vector2(
                    anchoredBL.x, anchoredTL.y + panelHeight);
            }

            ScavLibPlugin.Log.LogInfo(
                $"[ScavLib.Ugui.Dropdown] Positioned at anchored=({anchoredBL.x:F0}, {anchoredBL.y:F0}) " +
                $"width={panelWidth:F0} height={panelHeight:F0} " +
                $"overlay=({overlay.rect.width:F0}x{overlay.rect.height:F0})");
        }

        private static void RebuildLayoutUpwards(RectTransform leaf)
        {
            var node = leaf;
            int guard = 0;
            while (node != null && guard++ < 16)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(node);
                var parent = node.parent as RectTransform;
                if (parent == null) break;
                if (parent.GetComponent<Canvas>() != null) break;
                node = parent;
            }
        }

        private System.Collections.IEnumerator DeferredPosition()
        {
            yield return null;
            if (_panelGo != null && _panelGo.activeSelf)
                PositionPanelUnderBody();
        }

        internal void HandleOutsideClick(List<RaycastResult> casts, bool? pressed = null)
        {
            if (_panelGo == null || !_panelGo.activeSelf) return;
            if (!_bodyRect || !_bodyRect.gameObject.activeInHierarchy)
            {
                UguiOverlayLayer.CloseOpenDropdown();
                return;
            }
            if (!(pressed ?? Input.GetMouseButtonDown(0))) return;

            bool insidePanel = false;
            bool insideBody = false;
            if (casts != null)
            {
                for (int i = 0; i < casts.Count; i++)
                {
                    var t = casts[i].gameObject == null ? null : casts[i].gameObject.transform;
                    if (t == null) continue;
                    if (t.IsChildOf(_panelGo.transform)) { insidePanel = true; break; }
                    if (t == _bodyRect || t.IsChildOf(_bodyRect)) { insideBody = true; }
                }
            }
            if (!insidePanel && !insideBody)
                UguiOverlayLayer.CloseOpenDropdown();
        }
    }





    // WithTooltip attaches a UguiTooltipMarker to a control.
    public static class UguiTooltipExtensions
    {
        /// <summary>Adds a tooltip to a component and returns it for chaining.</summary>
        public static T WithTooltip<T>(this T component, string name, string desc = "")
            where T : Component
        {
            if (component != null)
                AttachTooltip(component.gameObject, name, desc);
            return component;
        }

        /// <summary>Adds a tooltip to a GameObject and returns it for chaining.</summary>
        public static GameObject WithTooltip(this GameObject go, string name, string desc = "")
        {
            AttachTooltip(go, name, desc);
            return go;
        }

        private static void AttachTooltip(GameObject go, string name, string desc)
        {
            if (go == null) return;

            // Store the hover text in a UguiTooltipMarker.
            // UIUtil.GetUITooltip queries the game's UITooltip component.
            // A ScavLib marker avoids a duplicate vanilla tooltip.
            var marker = go.GetComponent<UguiTooltipMarker>();
            if (marker == null) marker = go.AddComponent<UguiTooltipMarker>();
            marker.TipName = name ?? "";
            marker.TipDesc = desc ?? "";

            // The control must receive raycasts so the overlay can hit its marker.
            var graphic = go.GetComponent<Graphic>();
            if (graphic != null) graphic.raycastTarget = true;
        }
    }
}
