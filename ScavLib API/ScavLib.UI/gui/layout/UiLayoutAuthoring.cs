using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using ScavLib.assets;
using ScavLib.gui.ugui;
using ScavLib.minigame;
using UnityEngine;

namespace ScavLib.gui.layout
{
    public sealed partial class UiLayout
    {
        private static readonly Regex RowField = new Regex(@"\$\{([A-Za-z0-9_.-]+)\}", RegexOptions.CultureInvariant);

        /// <summary>Builds a layout in a new child of an existing native or Mod UI.</summary>
        public UiLayoutView Attach(RectTransform parent, string owner, UiLayoutBindings bindings = null, UguiTheme theme = null)
            => Attach(parent, owner, bindings, theme, null);

        private UiLayoutView Attach(RectTransform parent, string owner, UiLayoutBindings bindings, UguiTheme theme, MinigameSession session)
        {
            ModAssets.RequireGameThread();
            if (!parent) throw new ArgumentNullException(nameof(parent));
            var actions = ResolveActions(bindings);
            var root = (RectTransform)new GameObject("SLA layout", typeof(RectTransform)).transform;
            root.gameObject.layer = parent.gameObject.layer;
            root.SetParent(parent, false);
            root.anchorMin = Vector2.zero;
            root.anchorMax = Vector2.one;
            root.offsetMin = root.offsetMax = Vector2.zero;
            try { return BuildView(root, owner, bindings, actions, theme ?? UguiTheme.Default, session, ownsRoot: true); }
            catch { UnityEngine.Object.Destroy(root.gameObject); throw; }
        }

        private JObject ExpandLayout(UiLayoutBindings bindings, Dictionary<string, JObject> templates = null)
        {
            var root = (JObject)_document["layout"];
            if (!root.DescendantsAndSelf().OfType<JObject>().Any(node => (string)node["type"] == "list")) return root;
            var copy = (JObject)root.DeepClone();
            int count = 0;
            Expand(copy, bindings, null, "", ref count, templates);
            return copy;
        }

        private void Expand(JObject node, UiLayoutBindings bindings, JObject row, string prefix, ref int count,
            Dictionary<string, JObject> templates = null)
        {
            if (++count > 4096) throw Issue(node, null, "A rendered layout is limited to 4096 controls.");
            if (node["id"] is JValue id && prefix.Length > 0) node["id"] = prefix + (string)id;
            if (prefix.Length > 0 && node["action"] is JObject action && action["target"] != null)
                action["scope"] = prefix;
            if (row != null)
                foreach (string key in new[] { "text", "tooltip", "placeholder" })
                    if (node[key] is JValue text)
                        node[key] = RowField.Replace((string)text, match =>
                            row[match.Groups[1].Value] is JValue value ? Convert.ToString(value.Value, CultureInfo.InvariantCulture) : match.Value);

            if ((string)node["type"] == "list")
            {
                string source = (string)node["source"];
                if (bindings == null || !bindings.Lists.TryGetValue(source, out var rows))
                    throw Issue(node, "source", $"List '{source}' has no binding.");
                var template = (JObject)node["template"];
                if (templates != null) templates[(string)node["id"]] = template;
                node.Remove("source");
                node.Remove("template");
                node["type"] = "stack";
                var children = new JArray();
                node["children"] = children;
                for (int i = 0; i < rows.Length; i++)
                {
                    var child = (JObject)template.DeepClone();
                    children.Add(child);
                    Expand(child, bindings, rows[i], $"{(string)node["id"]}/{i}/", ref count, templates);
                }
            }
            else if (node["children"] is JArray children)
                foreach (var child in children.Cast<JObject>()) Expand(child, bindings, row, prefix, ref count, templates);
        }

        /// <summary>Builds a standalone HTML preview with the same layout hierarchy and bound text.</summary>
        public string CreateHtmlPreview(UiLayoutBindings bindings = null)
        {
            string title = Localized((JObject)_document["window"], "title", bindings, "SLA layout");
            var html = new StringBuilder("<!doctype html><meta charset=\"utf-8\"><title>").Append(Escape(title))
                .Append("</title><style>body{font:16px system-ui;background:#171a20;color:#eef0f4;margin:24px}main{max-width:960px;margin:auto}h1{font-size:1.2rem}section{box-sizing:border-box;min-width:0}input,button,select,progress{font:inherit;max-width:100%}.row{display:flex}.stack,.tab{display:flex;flex-direction:column}.scroll{overflow:auto}.canvas{position:relative}.grid{display:grid}section[hidden]{display:none}</style><main><h1>")
                .Append(Escape(title)).Append("</h1>");
            PreviewNode(html, ExpandLayout(bindings), bindings);
            return html.Append("</main>").ToString();
        }

        /// <summary>Writes a standalone browser preview to the supplied local file.</summary>
        public void ExportHtmlPreview(string path, UiLayoutBindings bindings = null) =>
            File.WriteAllText(path, CreateHtmlPreview(bindings), new UTF8Encoding(false));

        private static void PreviewNode(StringBuilder html, JObject node, UiLayoutBindings bindings)
        {
            string type = (string)node["type"];
            string text = Escape(Localized(node, "text", bindings));
            string value = Escape((string)node["value"]);
            string disabled = (bool?)node["enabled"] == false ? " disabled" : "";
            html.Append("<section class=\"").Append(type).Append("\" id=\"").Append(Escape((string)node["id"]))
                .Append("\" title=\"").Append(Escape((string)node["tooltip"])).Append("\"");
            if ((bool?)node["visible"] == false) html.Append(" hidden");
            html.Append(" style=\"");
            if (node["width"] != null) CssPixels(html, "width", node["width"]);
            if (node["height"] != null) CssPixels(html, "height", node["height"]);
            if (node["spacing"] != null) CssPixels(html, "gap", node["spacing"]);
            var pivot = ReadPivot(node);
            if (node["rect"] is JArray rect)
            {
                var (min, max) = ReadAnchors(node);
                float width = (float)rect[2], height = (float)rect[3];
                html.Append("position:absolute;");
                // The stretched part follows the anchor span. The pixel offset is measured from the pivot.
                CssLength(html, "left", min.x, (float)rect[0] - pivot.x * width);
                CssLength(html, "top", 1f - max.y, (float)rect[1] - (1f - pivot.y) * height);
                CssLength(html, "width", max.x - min.x, width);
                CssLength(html, "height", max.y - min.y, height);
            }
            if (node["rotation"] != null || node["scale"] != null)
            {
                var scale = ReadPoint(node["scale"], Vector2.one);
                html.Append("transform-origin:").Append(CssNumber(pivot.x * 100f)).Append("% ")
                    .Append(CssNumber((1f - pivot.y) * 100f)).Append("%;transform:rotate(")
                    .Append(CssNumber(-((float?)node["rotation"] ?? 0f))).Append("deg) scale(")
                    .Append(CssNumber(scale.x)).Append(',').Append(CssNumber(scale.y)).Append(");");
            }
            if (type == "grid") html.Append("grid-template-columns:repeat(").Append((int?)node["columns"] ?? 2).Append(",1fr);");
            if (type == "canvas" && node["height"] == null && node["children"] is JArray children && children.Count != 0)
                CssPixels(html, "height", new JValue(children.Max(child => (float)child["rect"][1] + (float)child["rect"][3])));
            html.Append("\">");
            switch (type)
            {
                case "label": html.Append(text); break;
                case "button": html.Append("<button").Append(disabled).Append('>').Append(text).Append("</button>"); break;
                case "toggle": html.Append("<label><input type=checkbox").Append(disabled).Append((bool?)node["value"] == true ? " checked" : "").Append('>').Append(text).Append("</label>"); break;
                case "number":
                case "slider":
                case "input":
                    html.Append(text).Append("<input type=\"").Append(type == "slider" ? "range" : type == "number" ? "number" : "text")
                        .Append("\" value=\"").Append(value).Append("\" placeholder=\"").Append(Escape(Localized(node, "placeholder", bindings))).Append('"');
                    foreach (string key in new[] { "min", "max", "step" })
                        if (node[key] != null) html.Append(' ').Append(key).Append("=\"").Append(Escape((string)node[key])).Append('"');
                    html.Append(disabled).Append('>'); break;
                case "dropdown":
                    html.Append("<select").Append(disabled).Append('>');
                    int selected = (int?)node["value"] ?? 0;
                    var options = (JArray)node["options"];
                    for (int i = 0; i < options.Count; i++) html.Append(i == selected ? "<option selected>" : "<option>").Append(Escape((string)options[i])).Append("</option>");
                    html.Append("</select>"); break;
                case "progress": html.Append("<progress max=1 value=\"").Append(value).Append("\"></progress>"); break;
                case "tab": html.Append("<h2>").Append(text).Append("</h2>"); break;
                case "image": html.Append(Escape((string)node["asset"] ?? (string)node["gameSprite"])); break;
                case "separator": html.Append("<hr>"); break;
            }
            if (node["children"] is JArray rows)
                foreach (var child in rows.Cast<JObject>()) PreviewNode(html, child, bindings);
            html.Append("</section>");
        }

        private static void CssPixels(StringBuilder html, string name, JToken pixels) =>
            CssLength(html, name, 0f, (float)pixels);

        private static string CssNumber(float value) => value.ToString(CultureInfo.InvariantCulture);

        private static void CssLength(StringBuilder html, string name, float fraction, float pixels)
        {
            html.Append(name).Append(':');
            if (fraction == 0f) html.Append(CssNumber(pixels)).Append("px;");
            else if (pixels == 0f) html.Append(CssNumber(fraction * 100f)).Append("%;");
            else html.Append("calc(").Append(CssNumber(fraction * 100f)).Append(pixels < 0f ? "% - " : "% + ")
                .Append(CssNumber(Mathf.Abs(pixels))).Append("px);");
        }

        private static string Escape(string text) => WebUtility.HtmlEncode(text ?? "");
    }
}
