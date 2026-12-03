using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScavLib.assets;
using UnityEngine;

namespace ScavLib.gui.layout
{
    /// <summary>A versioned SLA layout that can be reused for windows and native minigame screens.</summary>
    public sealed partial class UiLayout
    {
        private const int MaxLength = 1024 * 1024;
        private readonly JObject _document;
        private readonly string _source;

        private UiLayout(JObject document, string source)
        {
            _document = document;
            _source = source;
            Fields(document, "version window minigame layout");
            if (Integer(document, "version", 0) != 1) throw Issue(document, "version", "Expected layout version 1.");
            ReadWindow(Object(document, "window"));
            ReadMinigame(Object(document, "minigame"));
            ValidateNode(Object(document, "layout", required: true), new HashSet<string>(StringComparer.Ordinal), "");
        }

        public static UiLayout Parse(string json, string source = "layout")
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            if (json.Length > MaxLength) throw new InvalidDataException($"{source}: Layout exceeds 1 MiB.");
            try
            {
                using var reader = new JsonTextReader(new StringReader(json)) { MaxDepth = 64, DateParseHandling = DateParseHandling.None };
                var document = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (reader.Read()) throw new JsonReaderException("Unexpected data after the layout document.");
                return new UiLayout(document, source);
            }
            catch (JsonReaderException ex)
            {
                throw new InvalidDataException($"{source} [{ex.Path}]: {ex.Message}", ex);
            }
        }

        /// <summary>Reads a UTF-8 layout from a file relative to the mod's directory.</summary>
        public static UiLayout LoadFile(ModAssets assets, string path) => Read(assets.File(path));

        /// <summary>Reads a UTF-8 layout from a manifest resource in the mod's assembly.</summary>
        public static UiLayout LoadEmbedded(ModAssets assets, string resource) => Read(assets.Embedded(resource));

        private static UiLayout Read(AssetBytes source)
        {
            try
            {
                source.Identify(out string path);
                using var stream = source.Open(path);
                using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
                var buffer = new char[MaxLength + 1];
                int read = reader.ReadBlock(buffer, 0, buffer.Length);
                return Parse(new string(buffer, 0, read), source.Name);
            }
            catch (Exception ex) when (ex is AssetIssue || ex is DecoderFallbackException)
            {
                throw new InvalidDataException($"{source.Name} [{source.Field}]: {ex.Message}", ex);
            }
        }

        private void ReadWindow(JObject window)
        {
            if (window == null) return;
            Fields(window, "title titleKey width height autoHeight showInMenu draggable blockGameInput closeButton closeOnEscape toggleKey");
            Text(window, "title");
            Text(window, "titleKey", key: true);
            Number(window, "width", 640f, 80f, 4096f);
            Number(window, "height", 480f, 80f, 4096f);
            Flags(window, "autoHeight showInMenu draggable blockGameInput closeButton closeOnEscape");
            Choice(window, "toggleKey", KeyCode.None);
        }

        private void ReadMinigame(JObject minigame)
        {
            if (minigame == null) return;
            Fields(minigame, "guideKey hand requiresItem canExit");
            Text(minigame, "guideKey", key: true);
            Choice(minigame, "hand", Minigame.HandSpriteType.Point);
            Flags(minigame, "requiresItem canExit");
        }

        private static readonly Dictionary<string, string> NodeFields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["stack"] = "children spacing padding",
            ["list"] = "source template spacing padding",
            ["row"] = "children spacing padding",
            ["grid"] = "children spacing padding columns cellWidth cellHeight",
            ["canvas"] = "children",
            ["scroll"] = "children spacing padding",
            ["tabs"] = "children value onChange",
            ["tab"] = "children text textKey",
            ["label"] = "text textKey",
            ["button"] = "text textKey onClick action enabled",
            ["image"] = "asset gameSprite pixelSize maxSize",
            ["toggle"] = "text textKey value onChange enabled",
            ["slider"] = "text textKey min max value onChange enabled",
            ["number"] = "min max value step integer onChange enabled",
            ["input"] = "value placeholder placeholderKey onChange onSubmit onEndEdit enabled",
            ["dropdown"] = "options value onChange enabled",
            ["progress"] = "value",
            ["space"] = "",
            ["separator"] = ""
        };

        private void ValidateNode(JObject node, HashSet<string> ids, string parent)
        {
            string type = Text(node, "type", key: true);
            if (type == null || !NodeFields.TryGetValue(type, out string fields)) throw Issue(node, "type", "Unknown or missing control type.");
            if ((type == "tab") != (parent == "tabs")) throw Issue(node, "type", "Tabs must contain tab pages, and tab pages require tabs.");
            Fields(node, (type == "tab" ? "type id " :
                "type id visible width height rect tooltip opacity dragTarget anchorMin anchorMax pivot rotation scale ") + fields);
            string id = Text(node, "id", key: true);
            if (id != null && !ids.Add(id)) throw Issue(node, "id", $"Duplicate control ID '{id}'.");
            Flags(node, "visible enabled integer");
            Number(node, "opacity", 1f, 0f, 1f);
            Text(node, "dragTarget", key: true);
            bool positioned = parent == "canvas";
            if (positioned != (node["rect"] != null)) throw Issue(node, "rect", "Use [x,y,width,height] for every child of a canvas.");
            if (positioned && (node["width"] != null || node["height"] != null))
                throw Issue(node, "rect", "Set the canvas child's size inside rect.");
            ValidateTransform(node, positioned);
            Number(node, "width", -1, 1, 4096);
            Number(node, "height", -1, 1, 4096);
            Number(node, "spacing", -1, 0, 256);
            if (node["padding"] != null) Vector(node, "padding", 4, 0, 256);
            if (type == "grid")
            {
                Integer(node, "columns", 2, 1, 32);
                Number(node, "cellWidth", 160, 1, 4096);
                Number(node, "cellHeight", 48, 1, 4096);
            }

            foreach (var key in new[] { "text", "textKey", "tooltip", "placeholder", "placeholderKey", "onClick", "onChange", "onSubmit", "onEndEdit" })
                Text(node, key, key: key.StartsWith("on", StringComparison.Ordinal) || key.EndsWith("Key", StringComparison.Ordinal));
            if (type == "button" && node["action"] != null) ValidateButtonAction(Object(node, "action", required: true));
            if (type == "image")
            {
                string asset = Text(node, "asset", key: true);
                string game = Text(node, "gameSprite", key: true);
                if ((asset == null) == (game == null)) throw Issue(node, "asset", "Choose one registered sprite asset or gameSprite.");
                Number(node, "pixelSize", 3, .01f, 64);
                Number(node, "maxSize", 128, 1, 4096);
            }
            if (type == "slider" || type == "number")
            {
                float min = Number(node, "min", type == "slider" ? 0 : -1000000);
                float max = Number(node, "max", type == "slider" ? 1 : 1000000);
                if (max <= min || float.IsInfinity(max - min)) throw Issue(node, "max", "Choose a finite range with max greater than min.");
                float value = Number(node, "value", Mathf.Clamp(0, min, max), min, max);
                float step = Number(node, "step", 1, .000001f);
                if (Bool(node, "integer", false) && new[] { min, max, value, step }.Any(n => n != Mathf.Round(n)))
                    throw Issue(node, "integer", "Integer controls require whole bounds, value and step.");
            }
            if (type == "toggle") Bool(node, "value", false);
            if (type == "list")
            {
                if (id == null) throw Issue(node, "id", "Give each list a control ID for its repeated rows.");
                if (Text(node, "source", key: true) == null) throw Issue(node, "source", "Name the bound list.");
                ValidateNode(Object(node, "template", required: true), new HashSet<string>(StringComparer.Ordinal), "list");
            }
            if (type == "input") Text(node, "value");
            if (type == "progress") Number(node, "value", 0, 0, 1);
            if (type == "dropdown")
            {
                var options = Array(node, "options", required: true);
                if (options.Count == 0) throw Issue(node, "options", "Provide at least one option.");
                foreach (var option in options)
                    if (option.Type != JTokenType.String) throw Issue(option, null, "Expected an option label.");
                Integer(node, "value", 0, 0, options.Count - 1);
            }
            var children = Array(node, "children");
            if (type == "tabs")
            {
                if (children == null || children.Count == 0) throw Issue(node, "children", "Provide at least one tab page.");
                Integer(node, "value", 0, 0, children.Count - 1);
            }
            if (children == null) return;
            foreach (var child in children)
            {
                if (!(child is JObject childNode)) throw Issue(child, null, "Expected a control object.");
                ValidateNode(childNode, ids, type);
            }
        }

        private void Fields(JObject obj, string allowed)
        {
            string[] keys = allowed.Split(' ');
            foreach (var field in obj.Properties())
                if (!keys.Contains(field.Name)) throw Issue(obj, field.Name, "Unknown field.");
        }

        private void Flags(JObject obj, string keys)
        {
            foreach (string key in keys.Split(' ')) Bool(obj, key, false);
        }

        private T Choice<T>(JObject obj, string key, T fallback) where T : struct, Enum
        {
            string text = Text(obj, key, key: true);
            if (text == null) return fallback;
            if (Enum.GetNames(typeof(T)).Any(name => name.Equals(text, StringComparison.OrdinalIgnoreCase)))
                return (T)Enum.Parse(typeof(T), text, ignoreCase: true);
            throw Issue(obj, key, $"Unknown {typeof(T).Name} value '{text}'.");
        }

        private void ValidateButtonAction(JObject action)
        {
            switch (Text(action, "type", key: true))
            {
                case "close":
                    Fields(action, "type");
                    return;
                case "show":
                case "hide":
                case "toggle":
                    Fields(action, "type target");
                    if (Text(action, "target", key: true) == null) throw Issue(action, "target", "Name the control to show or hide.");
                    return;
                case "openUrl":
                    Fields(action, "type url");
                    if (!Uri.TryCreate(Text(action, "url"), UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host) ||
                        (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                        throw Issue(action, "url", "Provide an absolute HTTP or HTTPS link.");
                    return;
                default:
                    throw Issue(action, "type", "Choose close, show, hide, toggle, or openUrl.");
            }
        }

        private JObject Object(JObject obj, string key, bool required = false) =>
            obj[key] is JObject value ? value : obj[key] == null && !required ? null : throw Issue(obj, key, "Expected an object.");

        private JArray Array(JObject obj, string key, bool required = false) =>
            obj[key] is JArray value ? value : obj[key] == null && !required ? null : throw Issue(obj, key, "Expected an array.");

        private string Text(JObject obj, string field, bool key = false)
        {
            var token = obj[field];
            if (token == null) return null;
            if (token.Type == JTokenType.String && (!key || (!string.IsNullOrWhiteSpace((string)token) && (string)token == ((string)token).Trim())))
                return (string)token;
            throw Issue(obj, field, key ? "Expected a nonempty name without surrounding whitespace." : "Expected a string.");
        }

        private bool Bool(JObject obj, string key, bool fallback) => obj?[key] == null ? fallback :
            obj[key].Type == JTokenType.Boolean ? (bool)obj[key] : throw Issue(obj, key, "Expected true or false.");

        private int Integer(JObject obj, string key, int fallback, int min = int.MinValue, int max = int.MaxValue)
        {
            if (obj[key] == null) return fallback;
            if (obj[key].Type == JTokenType.Integer && int.TryParse(obj[key].ToString(Formatting.None), out int value) && value >= min && value <= max)
                return value;
            throw Issue(obj, key, $"Expected an integer from {min} to {max}.");
        }

        private float Number(JObject obj, string key, float fallback, float min = float.MinValue, float max = float.MaxValue) =>
            obj[key] == null ? fallback : Finite(obj[key], min, max);

        private float Finite(JToken token, float min, float max)
        {
            if (token.Type == JTokenType.Float || token.Type == JTokenType.Integer)
            {
                float number = (float)token;
                if (number >= min && number <= max) return number;
            }
            throw Issue(token, null, $"Expected a finite number from {min} to {max}.");
        }

        private void Vector(JObject obj, string key, int count, float min, float max)
        {
            var vector = Array(obj, key, required: true);
            if (vector.Count != count) throw Issue(obj, key, $"Expected {count} values.");
            foreach (var value in vector) Finite(value, min, max);
        }

        private void ValidateTransform(JObject node, bool positioned)
        {
            foreach (string key in new[] { "anchorMin", "anchorMax", "pivot" })
            {
                if (node[key] == null) continue;
                if (key != "pivot" && !positioned) throw Issue(node, key, "Set anchors on a child of a canvas.");
                Vector(node, key, 2, 0f, 1f);
            }

            Number(node, "rotation", 0f);
            if (node["scale"] != null)
            {
                Vector(node, "scale", 2, float.MinValue, float.MaxValue);
                foreach (var axis in (JArray)node["scale"])
                    if ((float)axis == 0f) throw Issue(axis, null, "Scale must be nonzero.");
            }

            if (!positioned) return;
            var (min, max) = ReadAnchors(node);
            if (min.x > max.x || min.y > max.y) throw Issue(node, "anchorMax", "Each maximum anchor must be at least its minimum.");
            Vector(node, "rect", 4, -4096f, 4096f);
            var rect = (JArray)node["rect"];
            if (min.x == max.x) Finite(rect[2], 1f, 4096f);
            if (min.y == max.y) Finite(rect[3], 1f, 4096f);
        }

        private static (Vector2 Min, Vector2 Max) ReadAnchors(JObject node)
        {
            var min = ReadPoint(node["anchorMin"] ?? node["anchorMax"], Vector2.up);
            return (min, ReadPoint(node["anchorMax"], min));
        }

        private static Vector2 ReadPivot(JObject node) =>
            ReadPoint(node["pivot"], node["rect"] != null ? Vector2.up : Vector2.one * 0.5f);

        private static Vector2 ReadPoint(JToken value, Vector2 fallback) =>
            value == null ? fallback : new Vector2((float)value[0], (float)value[1]);

        private InvalidDataException Issue(JToken node, string field, string message)
        {
            string path = node.Path;
            if (field != null) path = path.Length == 0 ? field : path + "." + field;
            return new InvalidDataException($"{_source} [{(path.Length == 0 ? "$" : path)}]: {message}");
        }
    }
}
