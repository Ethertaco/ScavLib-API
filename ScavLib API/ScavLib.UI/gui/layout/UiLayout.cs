using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using ScavLib.assets;
using ScavLib.content;
using ScavLib.gui.ugui;
using ScavLib.minigame;
using UnityEngine;
using UnityEngine.UI;

namespace ScavLib.gui.layout
{
    /// <summary>Explicitly binds layout action names and optional text translations to a mod's code.</summary>
    public sealed class UiLayoutBindings
    {
        internal readonly Dictionary<string, Action<UiLayoutEvent>> Actions = new Dictionary<string, Action<UiLayoutEvent>>(StringComparer.Ordinal);
        internal readonly Dictionary<string, JObject[]> Lists = new Dictionary<string, JObject[]>(StringComparer.Ordinal);
        public Func<string, string> Localize { get; set; }

        public UiLayoutBindings Bind(string name, Action<UiLayoutEvent> handler)
        {
            if (string.IsNullOrWhiteSpace(name) || name != name.Trim()) throw new ArgumentException("Provide an action name.", nameof(name));
            Actions.Add(name, handler ?? throw new ArgumentNullException(nameof(handler)));
            return this;
        }

        /// <summary>Provides a snapshot of the records used by a list template.</summary>
        public UiLayoutBindings BindList(string name, IEnumerable<JObject> records)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Provide a list name.", nameof(name));
            if (records == null) throw new ArgumentNullException(nameof(records));
            var rows = records.Take(257).ToArray();
            if (rows.Length > 256 || rows.Any(row => row == null)) throw new ArgumentException("Use at most 256 non-null rows.", nameof(records));
            Lists[name] = rows.Select(row => (JObject)row.DeepClone()).ToArray();
            return this;
        }
    }

    public sealed class UiLayoutEvent
    {
        public string Action { get; }
        public string ControlId { get; }
        public object Value { get; }
        public UiLayoutView View { get; }
        public MinigameSession Session { get; }

        internal UiLayoutEvent(string action, string controlId, object value, UiLayoutView view, MinigameSession session)
        {
            Action = action;
            ControlId = controlId;
            Value = value;
            View = view;
            Session = session;
        }
    }

    /// <summary>Provides stable, typed access to one embedded layout, window, or minigame view.</summary>
    public sealed class UiLayoutView
    {
        private readonly Dictionary<string, (RectTransform Slot, object Control)> _controls =
            new Dictionary<string, (RectTransform, object)>(StringComparer.Ordinal);
        private readonly Dictionary<(string Template, string Id), RectTransform> _rows =
            new Dictionary<(string, string), RectTransform>();
        internal Func<string, string, JObject, RectTransform> AddRow;
        internal Action OnDetach;
        internal Action CloseRequested;
        private bool _ownsRoot;

        public RectTransform Root { get; }
        internal UiLayoutView(RectTransform root, bool ownsRoot)
        {
            Root = root;
            _ownsRoot = ownsRoot;
        }

        /// <summary>Removes an embedded layout and its controls from their native parent.</summary>
        public bool Detach()
        {
            if (!_ownsRoot || !Root) return false;
            _ownsRoot = false;
            OnDetach?.Invoke();
            OnDetach = null;
            AddRow = null;
            ClosePopup(Root);
            _controls.Clear();
            _rows.Clear();
            Root.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(Root.gameObject);
            return true;
        }

        /// <summary>Builds a row from the identified list's template and scopes control IDs to the supplied instance ID.</summary>
        public RectTransform CloneTemplate(string templateId, string instanceId, JObject values)
        {
            if (string.IsNullOrWhiteSpace(instanceId) || instanceId.Contains("/"))
                throw new ArgumentException("Use a nonempty row ID without slashes.", nameof(instanceId));
            if (!Root || AddRow == null) throw new InvalidOperationException("The layout view has closed.");
            if (_rows.ContainsKey((templateId, instanceId))) throw new ArgumentException("This template instance already exists.", nameof(instanceId));
            var root = AddRow(templateId, instanceId, values ?? new JObject());
            TrackRow(templateId, instanceId, root);
            return root;
        }

        public bool RemoveTemplate(string templateId, string instanceId)
        {
            if (!_rows.TryGetValue((templateId, instanceId), out var root) || !root) return false;
            RemoveSubtree(root);
            return true;
        }

        internal void TrackRow(string template, string id, RectTransform root) => _rows.Add((template, id), root);

        internal void RemoveSubtree(RectTransform root)
        {
            ClosePopup(root);
            foreach (var key in _controls.Where(entry => entry.Value.Slot && (entry.Value.Slot == root || entry.Value.Slot.IsChildOf(root))).Select(entry => entry.Key).ToArray())
                _controls.Remove(key);
            foreach (var key in _rows.Where(entry => entry.Value && (entry.Value == root || entry.Value.IsChildOf(root))).Select(entry => entry.Key).ToArray())
                _rows.Remove(key);
            root.gameObject.SetActive(false);
            if (root.parent is RectTransform parent) LayoutRebuilder.MarkLayoutForRebuild(parent);
            UnityEngine.Object.Destroy(root.gameObject);
        }

        internal void Add(string id, RectTransform slot, object control)
        {
            if (id != null) _controls.Add(id, (slot, control));
        }

        public bool TryGet<T>(string id, out T control) where T : class
        {
            control = null;
            if (!Root || id == null || !_controls.TryGetValue(id, out var entry) || !entry.Slot) return false;
            control = entry.Control as T ?? entry.Slot as T;
            return control != null && (!(control is UnityEngine.Object unity) || unity);
        }

        public T Get<T>(string id) where T : class => TryGet<T>(id, out var control) ? control :
            throw new KeyNotFoundException($"Layout has no live {typeof(T).Name} control '{id}'.");

        public void SetVisible(string id, bool visible)
        {
            var slot = Get<RectTransform>(id);
            if (!visible) ClosePopup(slot);
            slot.gameObject.SetActive(visible);
            if (slot.parent is RectTransform parent) LayoutRebuilder.MarkLayoutForRebuild(parent);
        }

        public void SetEnabled(string id, bool enabled) => SetEnabled(Get<RectTransform>(id), enabled);
        public void SetOpacity(string id, float opacity) => SetOpacity(Get<RectTransform>(id), opacity);

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RectTransform, SlotDisplay> Display =
            new System.Runtime.CompilerServices.ConditionalWeakTable<RectTransform, SlotDisplay>();

        internal static void SetOpacity(RectTransform slot, float opacity)
        {
            if (!(opacity >= 0f && opacity <= 1f)) throw new ArgumentOutOfRangeException(nameof(opacity));
            var display = Display.GetOrCreateValue(slot);
            display.Opacity = opacity;
            display.Apply(slot);
        }

        internal static void SetEnabled(RectTransform slot, bool enabled)
        {
            var display = Display.GetOrCreateValue(slot);
            display.Enabled = enabled;
            display.Apply(slot);
            if (!enabled) ClosePopup(slot);
        }

        private sealed class SlotDisplay
        {
            internal float Opacity = 1f;
            internal bool Enabled = true;

            internal void Apply(RectTransform slot)
            {
                var group = slot.GetComponent<CanvasGroup>() ?? slot.gameObject.AddComponent<CanvasGroup>();
                group.interactable = group.blocksRaycasts = Enabled;
                group.alpha = Opacity * (Enabled ? 1f : .55f);
            }
        }

        internal static void ClosePopup(RectTransform root)
        {
            if (UguiOverlayLayer.OpenDropdown?.BelongsTo(root) == true) UguiOverlayLayer.CloseOpenDropdown();
        }
    }

    public sealed class UiLayoutWindow : UguiWindowBase, IDisposable
    {
        private readonly Func<string> _title;
        private readonly Func<UguiBuilder, UiLayoutView> _build;
        private bool _disposed;

        public UiLayoutView View { get; private set; }
        public override string Title => _title();
        public override UguiTheme Theme { get; }
        public override KeyCode ToggleKey { get; }
        public override float Width { get; }
        public override float Height { get; }
        public override bool AutoSizeHeight { get; }
        public override bool ShowInMenu { get; }
        public override bool DefaultDraggable { get; }
        public override bool DefaultBlockGameInput { get; }
        public override bool DefaultShowCloseButton { get; }
        protected override bool CloseOnEscape { get; }
        protected override bool CanShow => !_disposed && (ShowInMenu || (PlayerCamera.main && PlayerCamera.main.body));

        internal UiLayoutWindow(JObject options, UguiTheme theme, Func<string> title, Func<UguiBuilder, UiLayoutView> build)
        {
            _title = title;
            _build = build;
            Theme = theme;
            ToggleKey = options?["toggleKey"] == null ? KeyCode.None : (KeyCode)Enum.Parse(typeof(KeyCode), (string)options["toggleKey"], true);
            Width = (float?)options?["width"] ?? 640;
            Height = (float?)options?["height"] ?? 480;
            AutoSizeHeight = (bool?)options?["autoHeight"] ?? false;
            ShowInMenu = (bool?)options?["showInMenu"] ?? true;
            DefaultDraggable = (bool?)options?["draggable"] ?? true;
            DefaultBlockGameInput = (bool?)options?["blockGameInput"] ?? true;
            DefaultShowCloseButton = (bool?)options?["closeButton"] ?? true;
            CloseOnEscape = (bool?)options?["closeOnEscape"] ?? true;
        }

        protected override void Build(UguiBuilder builder)
        {
            View = _build(builder);
            View.CloseRequested = Hide;
        }
        protected override void OnHide() => UiLayoutView.ClosePopup(View?.Root);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseWindow();
            View = null;
        }
    }

    public sealed partial class UiLayout
    {
        /// <summary>Creates and registers a window with the normal SLA host. Call Show when needed.</summary>
        public UiLayoutWindow CreateWindow(string owner, UiLayoutBindings bindings = null, UguiTheme theme = null)
        {
            ModAssets.RequireGameThread();
            var actions = ResolveActions(bindings);
            var options = (JObject)_document["window"];
            var style = theme ?? UguiTheme.Default;
            var window = new UiLayoutWindow(options, style, () => Localized(options, "title", bindings, "SLA"),
                builder => BuildView(builder.Content, owner, bindings, actions, style, null));
            UguiWindowBase.Register(window);
            return window;
        }

        /// <summary>Registers a native minigame that builds a fresh view on each start.</summary>
        public ContentRegistrationResult RegisterMinigame(string id, string owner, UiLayoutBindings bindings = null,
            Action<MinigameSession, UiLayoutView> onStart = null, Action<MinigameSession, MinigameResult> onEnd = null,
            UguiTheme theme = null)
        {
            ModAssets.RequireGameThread();
            var actions = ResolveActions(bindings);
            var options = (JObject)_document["minigame"] ?? new JObject();
            var style = theme ?? UguiTheme.Default;
            UiLayoutView view = null;
            UiLayoutHand hand = null;
            return MinigameBuilder.Create(id, owner)
                .WithGuide((string)options["guideKey"])
                .WithHand(Choice(options, "hand", Minigame.HandSpriteType.Point))
                .RequiresItem(Bool(options, "requiresItem", false)).CanExit(Bool(options, "canExit", true))
                .OnStart(session =>
                {
                    var screen = session.CreateEmptyScreen("SLA layout " + id);
                    hand = new UiLayoutHand(screen);
                    view = BuildView(screen, owner, bindings, actions, style, session);
                    onStart?.Invoke(session, view);
                })
                .OnUpdate((session, _) => hand?.Update(session.HandScreenPosition, session.HandPressed, session.HandHeld,
                    session.HandReleased, Input.mouseScrollDelta))
                .OnEnd((session, result) =>
                {
                    hand?.Release();
                    hand = null;
                    UiLayoutView.ClosePopup(view?.Root);
                    view = null;
                    onEnd?.Invoke(session, result);
                }).Register();
        }

        /// <summary>Attaches JSON controls to a running original minigame, driven by the game's hand cursor.</summary>
        public UiLayoutView AttachToMinigame(MinigameSession session, string owner, UiLayoutBindings bindings = null, UguiTheme theme = null)
        {
            if (session == null || session.Result.HasValue || !(session.Screen is RectTransform screen))
                throw new ArgumentException("Use a running minigame session with an existing screen.", nameof(session));
            var view = Attach(screen, owner, bindings, theme, session);
            var hand = new UiLayoutHand(view.Root);
            void UpdateHand(MinigameSession active) =>
                hand.Update(active.HandScreenPosition, active.HandPressed, active.HandHeld, active.HandReleased, Input.mouseScrollDelta);
            void Close(MinigameSession active, MinigameResult _) => view.Detach();
            session.Updated += UpdateHand;
            session.Ended += Close;
            view.OnDetach = () =>
            {
                session.Updated -= UpdateHand;
                session.Ended -= Close;
                hand.Release();
            };
            return view;
        }

        private Dictionary<string, Action<UiLayoutEvent>> ResolveActions(UiLayoutBindings bindings)
        {
            var result = new Dictionary<string, Action<UiLayoutEvent>>(StringComparer.Ordinal);
            foreach (var field in ((JObject)_document["layout"]).DescendantsAndSelf().OfType<JProperty>())
            {
                if (field.Name != "onClick" && field.Name != "onChange" && field.Name != "onSubmit" && field.Name != "onEndEdit") continue;
                string name = (string)field.Value;
                if (bindings == null || !bindings.Actions.TryGetValue(name, out var handler))
                    throw Issue(field.Value, null, $"Action '{name}' has no binding.");
                result[name] = handler;
            }
            return result;
        }

        private static string Localized(JObject node, string field, UiLayoutBindings bindings, string fallback = "")
        {
            string text = (string)node?[field] ?? fallback;
            var key = (string)node?[field + "Key"];
            if (key == null) return text;
            var translated = bindings?.Localize != null ? bindings.Localize(key) : Locale.currentLang != null ? Locale.GetOther(key) : null;
            return string.IsNullOrEmpty(translated) || translated == key ? text : translated;
        }

        private UiLayoutView BuildView(RectTransform root, string owner, UiLayoutBindings bindings,
            Dictionary<string, Action<UiLayoutEvent>> actions, UguiTheme theme, MinigameSession session, bool ownsRoot = false)
        {
            UguiFontManager.EnsurePrimaryResolved();
            UguiBuilder.EnsureVerticalLayout(root, theme).childForceExpandWidth = false;
            var view = new UiLayoutView(root, ownsRoot);
            var context = new ViewBuild(view, owner, bindings, actions, theme, session);
            BuildNode(ExpandLayout(bindings, context.Templates), root, context);
            view.AddRow = (templateId, instanceId, values) =>
            {
                var parent = view.Get<RectTransform>(templateId);
                if (!context.Templates.TryGetValue(templateId, out var template))
                    throw new KeyNotFoundException($"'{templateId}' has no reusable layout template.");
                var row = (JObject)template.DeepClone();
                int count = 0;
                Expand(row, bindings, values, $"{templateId}/{instanceId}/", ref count, context.Templates);
                int before = parent.childCount;
                try { return BuildNode(row, parent, context); }
                catch
                {
                    for (int i = before; i < parent.childCount; i++)
                        view.RemoveSubtree((RectTransform)parent.GetChild(i));
                    throw;
                }
            };
            return view;
        }

        private sealed class ViewBuild
        {
            internal readonly UiLayoutView View;
            internal readonly string Owner;
            internal readonly UiLayoutBindings Bindings;
            internal readonly Dictionary<string, Action<UiLayoutEvent>> Actions;
            internal readonly UguiTheme Theme;
            internal readonly MinigameSession Session;
            internal readonly Dictionary<string, JObject> Templates = new Dictionary<string, JObject>(StringComparer.Ordinal);

            internal ViewBuild(UiLayoutView view, string owner, UiLayoutBindings bindings, Dictionary<string, Action<UiLayoutEvent>> actions,
                UguiTheme theme, MinigameSession session)
            {
                View = view;
                Owner = owner;
                Bindings = bindings;
                Actions = actions;
                Theme = theme;
                Session = session;
            }

            internal void Raise(JObject node, string field, object value)
            {
                string name = (string)node[field];
                if (name != null) Actions[name](new UiLayoutEvent(name, (string)node["id"], value, View, Session));
            }

            internal void Click(JObject node)
            {
                Raise(node, "onClick", null);
                if (!(node["action"] is JObject action)) return;
                string type = (string)action["type"];
                switch (type)
                {
                    case "close":
                        if (View.CloseRequested != null) View.CloseRequested();
                        else if (!View.Detach()) Session?.Cancel();
                        return;
                    case "openUrl":
                        Application.OpenURL((string)action["url"]);
                        return;
                }

                string target = (string)action["target"];
                string id = (string)action["scope"] + target;
                if (!View.TryGet<RectTransform>(id, out var slot))
                {
                    id = target;
                    if (!View.TryGet<RectTransform>(id, out slot))
                    {
                        Debug.LogWarning($"[ScavLib] Layout action target '{target}' is unavailable.");
                        return;
                    }
                }
                View.SetVisible(id, type == "show" || (type == "toggle" && !slot.gameObject.activeSelf));
            }
        }

        private RectTransform BuildNode(JObject node, RectTransform parent, ViewBuild context)
        {
            string type = (string)node["type"];
            string id = (string)node["id"];
            var go = new GameObject(id ?? type, typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            var slot = (RectTransform)go.transform;
            slot.SetParent(parent, false);
            slot.pivot = ReadPivot(node);
            if (node["rotation"] != null) slot.localRotation = Quaternion.Euler(0f, 0f, (float)node["rotation"]);
            if (node["scale"] != null)
            {
                var scale = ReadPoint(node["scale"], Vector2.one);
                slot.localScale = new Vector3(scale.x, scale.y, 1f);
            }
            var size = go.AddComponent<LayoutElement>();
            size.preferredWidth = (float?)node["width"] ?? -1;
            size.preferredHeight = (float?)node["height"] ?? -1;
            size.flexibleWidth = size.preferredWidth < 0 ? 1 : 0;
            if (node["rect"] is JArray rect)
            {
                var (min, max) = ReadAnchors(node);
                slot.anchorMin = min;
                slot.anchorMax = max;
                slot.anchoredPosition = new Vector2((float)rect[0], -(float)rect[1]);
                slot.sizeDelta = new Vector2((float)rect[2], (float)rect[3]);
            }

            object control;
            switch (type)
            {
                case "stack":
                case "row":
                case "grid":
                case "canvas":
                    LayoutGroup layout = null;
                    if (type == "stack") layout = UguiBuilder.EnsureVerticalLayout(slot, context.Theme);
                    if (type == "row")
                    {
                        var row = go.AddComponent<HorizontalLayoutGroup>();
                        row.childControlWidth = row.childControlHeight = true;
                        row.childForceExpandWidth = row.childForceExpandHeight = false;
                        layout = row;
                    }
                    if (type == "grid")
                    {
                        var grid = go.AddComponent<GridLayoutGroup>();
                        grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
                        grid.constraintCount = (int?)node["columns"] ?? 2;
                        grid.cellSize = new Vector2((float?)node["cellWidth"] ?? 160, (float?)node["cellHeight"] ?? 48);
                        layout = grid;
                    }
                    ConfigureGroup(node, layout, context.Theme);
                    if (type == "canvas" && size.preferredHeight < 0 && node["rect"] == null)
                    {
                        var elements = node["children"] as JArray;
                        size.preferredHeight = elements == null || elements.Count == 0 ? 0 :
                            elements.Max(child => (float)child["rect"][1] + (float)child["rect"][3]);
                    }
                    BuildChildren(node, slot, context);
                    control = slot;
                    break;
                default:
                    var builder = new UguiBuilder(slot, UguiFontManager.PrimaryFont, context.Theme);
                    if (node["rect"] != null) slot.GetComponent<VerticalLayoutGroup>().childForceExpandHeight = true;
                    control = BuildControl(type, node, builder, context);
                    break;
            }
            context.View.Add(id, slot, control);
            var tooltip = (string)node["tooltip"];
            if (!string.IsNullOrEmpty(tooltip)) go.WithTooltip(tooltip);
            if (node["opacity"] != null) UiLayoutView.SetOpacity(slot, (float)node["opacity"]);
            if (node["dragTarget"] is JValue target)
                go.AddComponent<UiLayoutDrag>().Bind(context.View, (string)target);
            if (node["enabled"] != null) UiLayoutView.SetEnabled(slot, (bool)node["enabled"]);
            if (node["visible"] != null) go.SetActive((bool)node["visible"]);
            return slot;
        }

        private static void ConfigureGroup(JObject node, LayoutGroup layout, UguiTheme theme)
        {
            if (!layout) return;
            float spacing = (float?)node["spacing"] ?? theme.Metrics.RowSpacing;
            if (layout is HorizontalOrVerticalLayoutGroup linear) linear.spacing = spacing;
            if (layout is VerticalLayoutGroup stack) stack.childForceExpandWidth = false;
            if (layout is GridLayoutGroup grid) grid.spacing = new Vector2(spacing, spacing);
            if (node["padding"] is JArray pad)
                layout.padding = new RectOffset((int)pad[0], (int)pad[1], (int)pad[2], (int)pad[3]);
        }

        private void BuildChildren(JObject node, RectTransform parent, ViewBuild context)
        {
            if (node["children"] is JArray children)
            {
                string id = (string)node["id"];
                bool repeat = id != null && context.Templates.ContainsKey(id);
                for (int index = 0; index < children.Count; index++)
                {
                    var root = BuildNode((JObject)children[index], parent, context);
                    if (repeat) context.View.TrackRow(id, index.ToString(System.Globalization.CultureInfo.InvariantCulture), root);
                }
            }
        }

        private object BuildControl(string type, JObject node, UguiBuilder ui, ViewBuild context)
        {
            string text = Localized(node, "text", context.Bindings);
            JToken value = node["value"];
            switch (type)
            {
                case "label": return ui.AddLabel(text);
                case "button": return ui.AddButton(text, () => context.Click(node));
                case "toggle": return ui.AddToggle(text, (bool?)value ?? false, next => context.Raise(node, "onChange", next));
                case "input":
                    var input = ui.AddInputField((string)value ?? "", Localized(node, "placeholder", context.Bindings),
                        next => context.Raise(node, "onChange", next), next => context.Raise(node, "onEndEdit", next));
                    input.onSubmit.AddListener(next => context.Raise(node, "onSubmit", next));
                    return input;
                case "slider":
                    float min = (float?)node["min"] ?? 0, max = (float?)node["max"] ?? 1;
                    return ui.AddSlider(text, min, max, (float?)value ?? Mathf.Clamp(0, min, max), next => context.Raise(node, "onChange", next));
                case "number":
                    float lower = (float?)node["min"] ?? -1000000, upper = (float?)node["max"] ?? 1000000;
                    return ui.AddNumberField((float?)value ?? Mathf.Clamp(0, lower, upper), (float?)node["step"] ?? 1, lower, upper,
                        (bool?)node["integer"] ?? false, next => context.Raise(node, "onChange", next));
                case "progress": return ui.AddProgressBar((float?)value ?? 0);
                case "image":
                    string key = (string)node["asset"];
                    Sprite sprite;
                    if (key != null) ModAssets.TryGet(context.Owner, key, out sprite);
                    else sprite = ResourceLookupCache.FindSpriteAny((string)node["gameSprite"]);
                    return ui.AddImage(sprite, (float?)node["pixelSize"] ?? 3, (float?)node["maxSize"]) ??
                        throw Issue(node, key == null ? "gameSprite" : "asset", "The sprite could not be resolved.");
                case "dropdown":
                    var options = ((JArray)node["options"]).Values<string>().ToList();
                    var dropdown = ui.AddDropdown(options, (int?)value ?? 0, next => context.Raise(node, "onChange", next));
                    dropdown.UseLocalPopup(context.View.Root, context.Session != null);
                    return dropdown;
                case "scroll":
                    var (scroll, content) = ui.AddScrollView((float?)node["height"] ?? 180);
                    var layout = UguiBuilder.EnsureVerticalLayout(content, context.Theme);
                    ConfigureGroup(node, layout, context.Theme);
                    content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
                    BuildChildren(node, content, context);
                    return scroll;
                case "tabs":
                    var tabs = ui.BeginTabs();
                    foreach (var page in ((JArray)node["children"]).Cast<JObject>())
                    {
                        tabs.AddTab(Localized(page, "text", context.Bindings), pageUi =>
                        {
                            pageUi.Content.GetComponent<VerticalLayoutGroup>().childForceExpandWidth = false;
                            context.View.Add((string)page["id"], pageUi.Content, pageUi.Content);
                            BuildChildren(page, pageUi.Content, context);
                        });
                    }
                    tabs.End();
                    tabs.Select((int?)value ?? 0);
                    tabs.SelectionChanged += next => context.Raise(node, "onChange", next);
                    return tabs;
                case "separator": ui.AddSeparator(); return ui.Content;
                case "space": ui.AddSpace((float?)node["height"] ?? -1); return ui.Content;
                default: throw Issue(node, "type", "Unknown control type.");
            }
        }
    }
}
