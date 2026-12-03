using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using ScavLib.i18n;
using ScavLib.item;
using ScavLib.status;
using UnityEngine;

namespace ScavLib.network
{
    /// <summary>Registered content that a host can share without transferring mod assemblies.</summary>
    public enum RoomContentKind { Item, Liquid, Recipe, Loot, Tile, Building, LiquidTile, Moodle, Locale }

    internal sealed partial class RoomDefinition
    {
        private readonly string _image, _activeImage;
        internal RoomContentKind Kind { get; }
        internal string Owner { get; }
        internal string Id { get; }
        internal JObject Payload { get; }
        private string Key => IsQualified(Kind) ? Id.Substring(Owner.Length + 1) : Id;
        internal IEnumerable<string> Images => new[] { _image, _activeImage }.Where(value => value != null);

        internal RoomDefinition(RoomContentKind kind, string owner, string id, string image, string activeImage, JObject payload = null)
        {
            if (!Enum.IsDefined(typeof(RoomContentKind), kind) || !RoomModCompatibility.ValidGuid(owner))
                throw new InvalidDataException("Invalid room content kind or owner.");
            if (IsQualified(kind) && id?.StartsWith(owner + ":", StringComparison.Ordinal) == true)
                id = id.Substring(owner.Length + 1);
            if (!RoomModCompatibility.ValidGuid(id)) throw new InvalidDataException("Invalid room definition ID.");
            Kind = kind;
            Owner = owner;
            Id = IsQualified(kind) ? owner + ":" + id : id;
            _image = image == null ? null : ModData.Address(owner, image);
            _activeImage = activeImage == null ? null : ModData.Address(owner, activeImage);
            if (kind != RoomContentKind.Building && activeImage != null)
                throw new InvalidDataException("Only buildings have an alternate room sprite.");
            if ((kind == RoomContentKind.Tile || kind == RoomContentKind.Building || kind == RoomContentKind.Moodle) && image == null)
                throw new InvalidDataException($"Publish a PNG sprite for room {kind} '{id}'.");
            Payload = payload;
        }

        private static bool IsQualified(RoomContentKind kind) => kind == RoomContentKind.Loot || kind == RoomContentKind.Tile ||
            kind == RoomContentKind.Building || kind == RoomContentKind.LiquidTile || kind == RoomContentKind.Moodle;

        internal JObject Capture()
        {
            JObject data;
            switch (Kind)
            {
                case RoomContentKind.Item: data = CaptureItem(); break;
                case RoomContentKind.Liquid: data = CaptureLiquid(); break;
                case RoomContentKind.Recipe: data = CaptureRecipe(); break;
                case RoomContentKind.Loot: data = CaptureLoot(); break;
                case RoomContentKind.Tile: data = CaptureTile(); break;
                case RoomContentKind.Building: data = CaptureBuilding(); break;
                case RoomContentKind.LiquidTile: data = CaptureLiquidTile(); break;
                case RoomContentKind.Moodle: data = CaptureMoodle(); break;
                default: data = LocaleManager.CaptureRoomText(Owner, Id); break;
            }
            if (data == null) throw new InvalidDataException($"Room {Kind} '{Id}' is unavailable or belongs to another mod.");
            if (ModData.Encode(data).Length > 16 * 1024) throw new InvalidDataException($"Room {Kind} '{Id}' exceeds 16 KiB.");
            return new JObject
            {
                ["kind"] = (int)Kind, ["owner"] = Owner, ["id"] = Key, ["data"] = data,
                ["image"] = _image?.Substring(Owner.Length + 1) ?? AutomaticItemImage(),
                ["activeImage"] = _activeImage?.Substring(Owner.Length + 1)
            };
        }

        private string AutomaticItemImage() => Kind == RoomContentKind.Item &&
            CustomItemRegistry.TryGet(Id, out var item) ? RoomContent.GetPublishedImageKey(Owner, item.Sprite) : null;

        internal static RoomDefinition Read(JToken value)
        {
            var fields = new RoomFields(value);
            var payload = fields.Object("data");
            if (ModData.Encode(payload).Length > 16 * 1024) throw new InvalidDataException("A room definition exceeds 16 KiB.");
            var kind = (RoomContentKind)fields.Integer("kind", 0, (int)RoomContentKind.Locale);
            if (kind == RoomContentKind.Locale) ReadTranslations(payload);
            return new RoomDefinition(kind,
                fields.Text("owner", 100), fields.Text("id", 100), fields.Text("image", 100, optional: true),
                fields.Text("activeImage", 100, optional: true), payload);
        }

        internal Action Install(Func<string, Sprite> image)
        {
            var fields = new RoomFields(Payload);
            Sprite sprite = _image == null ? null : image(_image);
            switch (Kind)
            {
                case RoomContentKind.Item: return InstallItem(fields, sprite, image);
                case RoomContentKind.Liquid: return InstallLiquid(fields);
                case RoomContentKind.Recipe: return InstallRecipe(fields);
                case RoomContentKind.Loot: return InstallLoot(fields);
                case RoomContentKind.Tile: return InstallTile(fields, sprite);
                case RoomContentKind.Building: return InstallBuilding(fields, sprite, _activeImage == null ? null : image(_activeImage));
                case RoomContentKind.LiquidTile: return InstallLiquidTile(fields, sprite);
                case RoomContentKind.Moodle: return InstallMoodle(fields, sprite, image);
                default: ReadTranslations(Payload); return null;
            }
        }

        private JObject CaptureMoodle()
        {
            if (!StatusRuntime.TryDefinition(Id, out var status) || status.Moodle == null) return null;
            var display = RoomMoodlePresentation.Write(Owner, status.Moodle.Fixed);
            if (display == null) return null;
            display["intensity"] = status.Intensity;
            display["stats"] = new JArray(status.Adjustments.Select(pair => new JObject
            {
                ["stat"] = (int)pair.Key, ["offset"] = pair.Value.Offset, ["multiplier"] = pair.Value.Multiplier
            }));
            return display;
        }

        private Action InstallMoodle(RoomFields fields, Sprite sprite, Func<string, Sprite> image)
        {
            if (StatusRuntime.TryDefinition(Id, out _)) return null;
            var moodle = RoomMoodlePresentation.Read(Owner, Id, fields, sprite, image);
            var builder = StatusBuilder.Create(Key, Owner).WithMoodle(moodle, fields.Integer("intensity", 0, 100));
            foreach (var value in fields.Array("stats", 16))
            {
                var stat = new RoomFields(value);
                builder.WithStatModifier((BodyStat)stat.Integer("stat", 0, 100), stat.Number("offset"), stat.Number("multiplier"));
            }
            var definition = builder.Register();
            return () => StatusRuntime.RemoveRoomDefinition(definition);
        }

        internal static IReadOnlyDictionary<string, string> ReadTranslations(JObject payload)
        {
            if (payload.Count > 64) throw new InvalidDataException("Too many room locale translations.");
            var translations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in payload.Properties())
            {
                if (!RoomModCompatibility.ValidGuid(entry.Name) || entry.Value.Type != JTokenType.String ||
                    ((string)entry.Value).Length > 1000 || translations.ContainsKey(entry.Name))
                    throw new InvalidDataException("Invalid room locale translation.");
                translations.Add(entry.Name, (string)entry.Value);
            }
            return translations;
        }
    }

    internal sealed class RoomFields
    {
        private readonly JObject _values;

        internal RoomFields(JToken values) => _values = values as JObject ?? throw new InvalidDataException("Expected a room definition object.");
        internal bool Has(string key) => _values[key] is JToken token && token.Type != JTokenType.Null;
        internal JObject Object(string key) => _values[key] as JObject ?? throw Invalid(key);
        internal JArray Array(string key, int max) =>
            _values[key] is JArray array && array.Count <= max ? array : throw Invalid(key);

        internal string Text(string key, int max, bool optional = false, bool empty = false)
        {
            if (optional && !Has(key)) return null;
            if (_values[key]?.Type != JTokenType.String) throw Invalid(key);
            string text = (string)_values[key];
            if (text.Length > max || (!empty && string.IsNullOrWhiteSpace(text))) throw Invalid(key);
            return text;
        }

        internal string Id(string key, bool optional = false)
        {
            string id = Text(key, 100, optional);
            if (id != null && !RoomModCompatibility.ValidGuid(id)) throw Invalid(key);
            return id;
        }

        internal bool Flag(string key)
        {
            if (_values[key]?.Type != JTokenType.Boolean) throw Invalid(key);
            return (bool)_values[key];
        }

        internal int Integer(string key, int min, int max) => IntegerValue(_values[key], key, min, max);

        internal static int IntegerValue(JToken value, string key, int min, int max)
        {
            if (value?.Type != JTokenType.Integer ||
                !int.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) ||
                number < min || number > max) throw Invalid(key);
            return number;
        }

        internal float Number(string key, float min = -100000f, float max = 100000f) =>
            NumberValue(_values[key], key, min, max);

        internal static float NumberValue(JToken value, string key, float min, float max)
        {
            if (value?.Type != JTokenType.Integer && value?.Type != JTokenType.Float) throw Invalid(key);
            float number = (float)value;
            if (!(number >= min && number <= max)) throw Invalid(key);
            return number;
        }

        internal static JArray WriteColor(Color color) => new JArray(color.r, color.g, color.b, color.a);

        internal Color Color(string key)
        {
            var values = Array(key, 4);
            if (values.Count != 4) throw Invalid(key);
            return new Color(NumberValue(values[0], key, 0f, 1f), NumberValue(values[1], key, 0f, 1f),
                NumberValue(values[2], key, 0f, 1f), NumberValue(values[3], key, 0f, 1f));
        }

        internal static InvalidDataException Invalid(string key) => new InvalidDataException($"Invalid room field '{key}'.");
    }
}
