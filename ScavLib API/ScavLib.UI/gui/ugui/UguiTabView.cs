using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ScavLib.gui.ugui
{
    /// <summary>
    /// Switches between pages created with UguiBuilder.BeginTabs().
    ///
    /// The row from BeginTabs contains the following children.
    /// The row's LayoutElement controls its displayed height.
    /// The header uses UguiHorizontalRow to divide the width equally among tabs.
    /// The body contains every page and shows the selected one.
    ///
    /// Selecting a tab updates page visibility and the row's preferred height.
    /// The outer VerticalLayoutGroup and ContentSizeFitter then recompute the layout.
    ///
    /// Example usage
    ///   using (var tabs = builder.BeginTabs())
    ///   {
    ///       tabs.AddTab("General", b => { b.AddLabel("..."); b.AddToggle(...); });
    ///       tabs.AddTab("Advanced", b => { b.AddSlider(...); });
    ///   }  // Disposal calls End(), which selects the first page and lays out the row.
    /// </summary>
    public sealed class UguiTabView : IDisposable
    {
        private readonly GameObject _rowGo;
        private readonly RectTransform _rowRect;
        private readonly TMP_FontAsset _font;
        private readonly UguiTheme _theme;
        private readonly LayoutElement _selfLayout;

        private RectTransform _headerRect;
        private RectTransform _bodyRect;

        private readonly List<TabPage> _pages = new List<TabPage>();
        private readonly List<Button> _tabButtons = new List<Button>();
        private int _activeIndex = -1;
        private bool _ended;

        private sealed class TabPage
        {
            public string Name;
            public Action<UguiBuilder> Build;
            public RectTransform PageRect;
            public ContentSizeFitter Fitter;
        }

        internal UguiTabView(GameObject rowGo, RectTransform rowRect, TMP_FontAsset font, UguiTheme theme)
        {
            _rowGo = rowGo;
            _rowRect = rowRect;
            _font = font ?? UguiFontManager.PrimaryFont;
            _theme = theme ?? UguiTheme.Default;

            // MakeRow in BeginTabs already added the LayoutElement that controls the row height.
            _selfLayout = rowGo.GetComponent<LayoutElement>();

            BuildSkeleton();
        }

        /// <summary>Adds a page with a tab label and a callback that builds its contents.</summary>
        public void AddTab(string name, Action<UguiBuilder> buildPage)
        {
            _pages.Add(new TabPage { Name = name, Build = buildPage });
        }

        /// <summary>Builds the tab buttons and pages, then selects the first page.</summary>
        public void End()
        {
            if (_ended) return;
            _ended = true;
            if (_pages.Count == 0) return;

            BuildHeaderButtons();
            BuildPages();
            Select(0);
        }

        public void Dispose() => End();

        // Header and body layout
        private void BuildSkeleton()
        {
            // Lay out the header and body vertically inside the row.
            var vlg = _rowGo.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = _theme.Metrics.RowSpacing;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.childAlignment = TextAnchor.UpperCenter;

            _headerRect = MakeChildRow("TabHeader", _theme.Metrics.TabHeaderHeight, expandHeight: false);
            // Give the header a horizontal layout with equal-width tabs.
            var hlg = _headerRect.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = _theme.Metrics.HorizontalSpacing;
            hlg.childControlWidth = true;
            hlg.childControlHeight = true;
            hlg.childForceExpandWidth = true;   // Stretch tabs to equal widths.
            hlg.childForceExpandHeight = true;
            hlg.childAlignment = TextAnchor.MiddleCenter;

            _bodyRect = MakeChildRow("TabBody", 0f, expandHeight: false);
            // Let the active page set the body's preferred height.
            var bodyVlg = _bodyRect.gameObject.AddComponent<VerticalLayoutGroup>();
            bodyVlg.childControlWidth = true;
            bodyVlg.childControlHeight = true;
            bodyVlg.childForceExpandWidth = true;
            bodyVlg.childForceExpandHeight = false;
            bodyVlg.childAlignment = TextAnchor.UpperCenter;
            // Use a content fitter to size the body to its active page.
            var bodyFitter = _bodyRect.gameObject.AddComponent<ContentSizeFitter>();
            bodyFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            bodyFitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        }

        private RectTransform MakeChildRow(string name, float preferredHeight, bool expandHeight)
        {
            var go = new GameObject(name);
            go.layer = LayerMask.NameToLayer("UI");
            go.transform.SetParent(_rowRect, false);
            var rect = go.AddComponent<RectTransform>();
            var le = go.AddComponent<LayoutElement>();
            if (preferredHeight > 0f) le.preferredHeight = preferredHeight;
            le.flexibleHeight = expandHeight ? 1f : 0f;
            return rect;
        }

        // Equal-width tab buttons
        private void BuildHeaderButtons()
        {
            float headerWidth = _rowRect.rect.width;
            if (headerWidth <= 1f) headerWidth = Mathf.Abs(_rowRect.sizeDelta.x);

            // Distribute tabs evenly across the header with UguiHorizontalRow.
            var row = new UguiHorizontalRow(
                _headerRect, headerWidth, _theme.Metrics.TabHeaderHeight,
                _font, _theme, commitRowHeight: _ => { });

            for (int i = 0; i < _pages.Count; i++)
            {
                int idx = i;
                row.AddFlexibleSmallButton(_pages[i].Name, () => Select(idx));
            }
            row.End();

            // Keep the tab buttons available for selection highlighting.
            _tabButtons.Clear();
            foreach (var btn in _headerRect.GetComponentsInChildren<Button>(true))
                _tabButtons.Add(btn);
        }

        // Give each page its own container and UguiBuilder.
        private void BuildPages()
        {
            foreach (var page in _pages)
            {
                var pageGo = new GameObject($"Page_{page.Name}");
                pageGo.layer = LayerMask.NameToLayer("UI");
                pageGo.transform.SetParent(_bodyRect, false);

                var pageRect = pageGo.AddComponent<RectTransform>();
                pageRect.anchorMin = Vector2.zero;
                pageRect.anchorMax = Vector2.one;

                // The page's builder adds its VerticalLayoutGroup.
                var pageFitter = pageGo.AddComponent<ContentSizeFitter>();
                pageFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
                pageFitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;

                page.PageRect = pageRect;
                page.Fitter = pageFitter;

                var pageBuilder = new UguiBuilder(pageRect, _font, _theme);
                page.Build?.Invoke(pageBuilder);

                pageGo.SetActive(false);
            }
        }

        /// <summary>Shows the page at the given index and recalculates the row height.</summary>
        public void Select(int index)
        {
            if (index < 0 || index >= _pages.Count) return;
            bool changed = _activeIndex != index;
            _activeIndex = index;

            for (int i = 0; i < _pages.Count; i++)
            {
                var pr = _pages[i].PageRect;
                if (pr != null) pr.gameObject.SetActive(i == index);
            }

            UpdateSelfHeight();
            if (changed) SelectionChanged?.Invoke(index);
        }

        /// <summary>Sets the row height to the header plus active page, then triggers layout.</summary>
        private void UpdateSelfHeight()
        {
            if (_selfLayout == null) return;

            // Rebuild the active page and body before measuring them.
            if (_activeIndex >= 0 && _pages[_activeIndex].PageRect != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate(_pages[_activeIndex].PageRect);
            LayoutRebuilder.ForceRebuildLayoutImmediate(_bodyRect);

            float bodyH = LayoutUtility.GetPreferredHeight(_bodyRect);
            float total = _theme.Metrics.TabHeaderHeight + _theme.Metrics.RowSpacing + bodyH;

            _selfLayout.preferredHeight = total;

            // Rebuild the parent so the window's layout and fitter account for the new height.
            LayoutRebuilder.ForceRebuildLayoutImmediate(_rowRect);
        }

        internal event Action<int> SelectionChanged;

        /// <summary>Gets the selected page index, or -1 when no page is selected.</summary>
        public int ActiveIndex => _activeIndex;
    }
}
