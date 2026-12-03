using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Bootstrap;
using Newtonsoft.Json.Linq;
using ScavLib.assets;
using ScavLib.compat.casmp;
using ScavLib.compat.ccl;
using ScavLib.item;
using ScavLib.item.patches;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ScavLib.network
{
    public enum RoomContentStage { Idle, Downloading, Applying, Ready, Failed }

    public readonly struct RoomContentProgress
    {
        public RoomContentStage Stage { get; }
        public int ReceivedBytes { get; }
        public int TotalBytes { get; }
        public string Error { get; }

        internal RoomContentProgress(RoomContentStage stage, int received, int total, string error)
        {
            Stage = stage;
            ReceivedBytes = received;
            TotalBytes = total;
            Error = error;
        }
    }

    /// <summary>Shares data, registered images and declarative native content within a Together room.</summary>
    public static class RoomContent
    {
        internal const int MaxPackageLength = 2 * 1024 * 1024;
        private const int DefinitionSchema = 1;
        private const int MaxEntries = 128;
        private const int MaxImageBytes = 256 * 1024;
        private const int MaxImageSide = 512;
        private const int MaxImagePixels = 2 * 1024 * 1024;
        private const int MaxDataLength = 16 * 1024;
        private static readonly Content Local = new Content();
        private static readonly HashSet<string> SpritePublishers = new HashSet<string>(StringComparer.Ordinal);
        private static Dictionary<string, Image> _capturingImages;
        private static Content _remote;
        private static readonly Dictionary<string, CustomItem> Installed =
            new Dictionary<string, CustomItem>(StringComparer.OrdinalIgnoreCase);
        private static Dictionary<string, ItemInfo> _catalog;

        /// <summary>Whether the connected room package has been checked and applied.</summary>
        public static bool IsReady => _remote != null;
        internal static bool HasCatalog => Item.GlobalItems != null && Liquids.Registry != null && Recipes.recipes != null;

        public static event Action ContentReceived;
        public static RoomContentProgress Progress { get; private set; }
        public static event Action<RoomContentProgress> ProgressChanged;

        internal static void SetProgress(RoomContentStage stage, int received = 0, int total = 0, string error = null)
        {
            if (Progress.Stage == stage && Progress.ReceivedBytes == received && Progress.TotalBytes == total && Progress.Error == error) return;
            var progress = new RoomContentProgress(stage, received, total, error);
            Progress = progress;
            if (ProgressChanged == null) return;
            foreach (Action<RoomContentProgress> subscriber in ProgressChanged.GetInvocationList())
            {
                try { subscriber(progress); }
                catch (Exception ex) { ModNetwork.LogFailure("room content progress", ex); }
            }
        }

        /// <summary>Shares a registered definition. Image keys refer to PNGs published by the same mod.</summary>
        public static void Share(string owner, RoomContentKind kind, string id, string imageKey = null, string activeImageKey = null)
        {
            PublicationAddress(owner, "definition");
            var definition = new RoomDefinition(kind, owner, id, imageKey, activeImageKey);
            foreach (string image in definition.Images)
                if (!Local.Images.ContainsKey(image) && (!SpritePublishers.Contains(owner) ||
                    !ModAssets.TryGet<Sprite>(owner, image.Substring(owner.Length + 1), out _)))
                    throw new ArgumentException($"Publish room image '{image}' first.");
            Local.Shares.Add((kind, definition.Id), definition);
            if (kind == RoomContentKind.Item) CclContentBackend.MarkSharedItem(owner, definition.Id);
        }

        /// <summary>Includes sprites registered under this mod's GUID when the host takes its room snapshot.</summary>
        public static void ShareRegisteredSprites(string owner)
        {
            PublicationAddress(owner, "registered-sprites");
            SpritePublishers.Add(owner);
        }

        public static void PublishData(string owner, string key, int version, JToken value)
        {
            string address = PublicationAddress(owner, key);
            if (version <= 0 || value == null || ModData.Encode(value).Length > MaxDataLength)
                throw new ArgumentException("Provide versioned JSON of at most 16 KiB.", nameof(value));
            Local.Data.Add(address, (version, value.DeepClone()));
        }

        /// <summary>Publishes a decoded sprite backed by PNG bytes. The same sprite is available locally.</summary>
        public static Sprite PublishImage(string owner, string key, byte[] png, float pixelsPerUnit = 8f, Vector2? pivot = null)
        {
            string address = PublicationAddress(owner, key);
            if (Local.Images.ContainsKey(address)) throw new ArgumentException($"Image '{address}' is already published.");
            byte[] bytes = png == null ? null : (byte[])png.Clone();
            var image = new Image(bytes, pixelsPerUnit, pivot ?? new Vector2(.5f, .5f));
            int existing = Local.Images.Values.Sum(entry => entry.Pixels);
            if (existing + image.Pixels > MaxImagePixels) throw new InvalidOperationException("The room's image budget is exhausted.");
            image.Load();
            Local.Images.Add(address, image);
            return image.Sprite;
        }

        internal static string GetPublishedImageKey(string owner, Sprite sprite)
        {
            if (!sprite) return null;
            string prefix = owner + ":";
            foreach (var entry in _capturingImages ?? Local.Images)
                if (ReferenceEquals(entry.Value.Sprite, sprite) && entry.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return entry.Key.Substring(prefix.Length);
            if (_capturingImages == null && SpritePublishers.Contains(owner))
                foreach (var entry in ModAssets.RegisteredSprites(owner))
                    if (ReferenceEquals(entry.Sprite, sprite)) return entry.Id;
            return null;
        }

        /// <summary>Publishes an item based on a stock item prefab and a PNG from the same mod.</summary>
        /// <returns>The stable game item ID, qualified by the mod GUID.</returns>
        public static string PublishItem(string owner, string key, ItemTemplate template, string name, string description,
            float weight, int value, string imageKey = null, bool combineable = false)
        {
            string address = PublicationAddress(owner, key);
            var entry = new ItemEntry(address, template, name, description, weight, value, imageKey, combineable);
            if (entry.Image != null && !Local.Images.ContainsKey(entry.Image))
                throw new ArgumentException($"Publish the item image '{entry.Image}' first.", nameof(imageKey));
            if (Local.Items.Values.Any(other => string.Equals(other.Id, entry.Id, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"Room item '{entry.Id}' is already declared.");
            Local.Items.Add(address, entry);
            if (Item.GlobalItems != null) InjectItems();
            return entry.Id;
        }

        public static bool TryGetData(string owner, string key, out int version, out JToken value)
        {
            ModAssets.RequireGameThread();
            string address = ModData.Address(owner, key);
            version = 0;
            value = null;
            if (!Local.Data.TryGetValue(address, out var entry) && _remote?.Data.TryGetValue(address, out entry) != true)
                return false;
            version = entry.Version;
            value = entry.Value.DeepClone();
            return true;
        }

        public static bool TryGetSprite(string owner, string key, out Sprite sprite)
        {
            ModAssets.RequireGameThread();
            string address = ModData.Address(owner, key);
            sprite = null;
            if (!Local.Images.TryGetValue(address, out var image) && _remote?.Images.TryGetValue(address, out image) != true)
                return SpritePublishers.Contains(owner) && ModAssets.TryGet(owner, key, out sprite);
            sprite = image.Sprite;
            return sprite != null;
        }

        private static string PublicationAddress(string owner, string key)
        {
            ModAssets.RequireGameThread();
            if (TogetherSession.IsRunning) throw new InvalidOperationException("Publish room content before opening or joining a room.");
            if (!RoomModCompatibility.ValidGuid(owner) || !Chainloader.PluginInfos.ContainsKey(owner))
                throw new ArgumentException("Use the GUID of a loaded BepInEx plugin.", nameof(owner));
            if (Local.Count >= MaxEntries) throw new InvalidOperationException("The room content registry is full.");
            return ModData.Address(owner, key);
        }

        internal static string Capture()
        {
            InjectItems();
            _capturingImages = CaptureImages();
            try
            {
                var value = new JObject
                {
                    ["data"] = new JObject(Local.Data.Select(pair => new JProperty(pair.Key, new JArray(pair.Value.Version, pair.Value.Value)))),
                    ["images"] = new JObject(_capturingImages.Select(pair => new JProperty(pair.Key, pair.Value.Write()))),
                    ["items"] = new JObject(Local.Items.Where(pair => Installed.ContainsKey(pair.Value.Id))
                        .Select(pair => new JProperty(pair.Key, pair.Value.Write()))),
                    ["definitionSchema"] = DefinitionSchema,
                    ["definitions"] = new JArray(CaptureDefinitions()),
                    ["liquidOrder"] = NativeTogetherContent.CaptureRoomLiquidOrder() is string[] liquids ? new JArray(liquids) : null
                };
                string json = ModData.Encode(value);
                if (json.Length > MaxPackageLength) throw new InvalidOperationException("Room content exceeds the 2 MiB wire limit.");
                return json;
            }
            finally { _capturingImages = null; }
        }

        private static Dictionary<string, Image> CaptureImages()
        {
            var images = new Dictionary<string, Image>(Local.Images, StringComparer.Ordinal);
            int pixels = images.Values.Sum(image => image.Pixels);
            int remaining = MaxEntries - Local.Count;
            foreach (string owner in SpritePublishers.OrderBy(owner => owner, StringComparer.Ordinal))
                foreach (var entry in ModAssets.RegisteredSprites(owner))
                {
                    string address = ModData.Address(owner, entry.Id);
                    if (images.ContainsKey(address)) continue;
                    var size = entry.Sprite.rect.size;
                    int area = (int)(size.x * size.y);
                    if (remaining == 0 || size.x > MaxImageSide || size.y > MaxImageSide || pixels + area > MaxImagePixels)
                    {
                        ScavLibPlugin.Log?.LogWarning($"[ScavLib] Skipped room sprite '{address}': image budget exceeded.");
                        continue;
                    }
                    try
                    {
                        var image = new Image(AssetCache.EncodeSpritePng(entry.Sprite), entry.Sprite.pixelsPerUnit,
                            entry.Sprite.pivot / size, entry.Sprite);
                        images.Add(address, image);
                        pixels += image.Pixels;
                        remaining--;
                    }
                    catch (Exception error) when (error is ArgumentException || error is InvalidDataException || error is UnityException)
                    {
                        ScavLibPlugin.Log?.LogWarning($"[ScavLib] Skipped room sprite '{address}': {error.Message}");
                    }
                }
            return images;
        }

        private static IEnumerable<JObject> CaptureDefinitions()
        {
            foreach (var entry in Local.Shares.Values.OrderBy(entry => entry.Kind))
            {
                JObject value;
                try { value = entry.Capture(); }
                catch (Exception error) when (error is ArgumentException || error is InvalidDataException ||
                    error is InvalidOperationException || error is Newtonsoft.Json.JsonException)
                {
                    ScavLibPlugin.Log?.LogWarning($"[ScavLib] Skipped room {entry.Kind} '{entry.Id}': {error.Message}");
                    continue;
                }
                yield return value;
            }
        }

        internal static void Apply(string json)
        {
            if (_remote != null) return;
            if (!(ModData.Decode(new JValue(json)) is JObject root) || !(root["data"] is JObject data) ||
                !(root["images"] is JObject images) || !(root["items"] is JObject items) ||
                (root["definitions"] != null && !(root["definitions"] is JArray)) ||
                data.Count + images.Count + items.Count + ((root["definitions"] as JArray)?.Count ?? 0) > MaxEntries)
                throw new InvalidDataException("Invalid room content package.");
            var content = new Content();
            try
            {
                foreach (var property in data.Properties())
                {
                    if (!ValidAddress(property.Name) || !(property.Value is JArray entry) || entry.Count != 2 ||
                        entry[0].Type != JTokenType.Integer || !int.TryParse(entry[0].ToString(), out int version) ||
                        version <= 0 || ModData.Encode(entry[1]).Length > MaxDataLength)
                        throw new InvalidDataException($"Invalid room data '{property.Name}'.");
                    content.Data.Add(property.Name, (version, entry[1]));
                }

                int pixels = 0;
                foreach (var property in images.Properties())
                {
                    if (!ValidAddress(property.Name)) throw new InvalidDataException("Invalid room image address.");
                    var image = Image.Read(property.Value);
                    if ((pixels += image.Pixels) > MaxImagePixels) throw new InvalidDataException("Room images exceed the pixel budget.");
                    content.Images.Add(property.Name, image);
                    image.Load();
                }
                var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var property in items.Properties())
                {
                    var item = ItemEntry.Read(property.Name, property.Value);
                    if (!ids.Add(item.Id) || (item.Image != null && !content.Images.ContainsKey(item.Image)))
                        throw new InvalidDataException($"Invalid item reference for '{item.Id}'.");
                    content.Items.Add(property.Name, item);
                }
                if (root["definitions"] is JArray definitions &&
                    root["definitionSchema"]?.Type == JTokenType.Integer && root["definitionSchema"].ToString() == DefinitionSchema.ToString())
                    foreach (var token in definitions)
                    {
                        try
                        {
                            var definition = RoomDefinition.Read(token);
                            if (definition.Images.Any(image => !content.Images.ContainsKey(image)))
                                throw new InvalidDataException($"Missing room resource for '{definition.Id}'.");
                            content.Shares.Add((definition.Kind, definition.Id), definition);
                        }
                        catch (Exception error) when (error is ArgumentException || error is InvalidDataException)
                        {
                            ScavLibPlugin.Log?.LogWarning($"[ScavLib] Skipped room definition: {error.Message}");
                        }
                    }
                string[] order = ReadLiquidOrder(root["liquidOrder"]);
                _remote = content;
                content.InstallLiquids();
                InjectItems();
                content.Install();
                PruneNativeLoot();
                content.AddCleanup(NativeTogetherContent.ApplyRoomLiquidOrder(order));
                i18n.LocaleManager.PerformInjection();
                TogetherTiles.Reset();
                TogetherPlaceables.ResetReplica();
                TogetherWorldLiquids.Reset();
            }
            catch
            {
                ClearRemote();
                content.Dispose();
                throw;
            }

            if (ContentReceived == null) return;
            foreach (Action subscriber in ContentReceived.GetInvocationList())
            {
                try { subscriber(); }
                catch (Exception ex) { ModNetwork.LogFailure("room content received", ex); }
            }
        }

        internal static void InjectItems()
        {
            if (Item.GlobalItems == null) return;
            if (!ReferenceEquals(_catalog, Item.GlobalItems))
            {
                _catalog = Item.GlobalItems;
                foreach (string id in Installed.Keys) UtilsCreatePatch.ForgetPreview(id);
                Installed.Clear();
            }
            Install(Local);
            if (_remote != null)
            {
                Install(_remote);
                foreach (var definition in _remote.Shares.Values.Where(entry => entry.Kind == RoomContentKind.Item))
                    _remote.TryInstall(definition);
            }
        }

        private static void Install(Content source)
        {
            foreach (var entry in source.Items.Values)
            {
                if (Installed.ContainsKey(entry.Id) || CustomItemRegistry.Contains(entry.Id) || _catalog.ContainsKey(entry.Id)) continue;
                string template = entry.Template.ToResourceId();
                if (!_catalog.TryGetValue(template, out var stock) || stock.GetType() != typeof(ItemInfo) ||
                    !(PrefabTemplateCache.Resolve(template) is GameObject prefab) || prefab.GetComponent<Item>() == null)
                {
                    ScavLibPlugin.Log.LogWarning($"[ScavLib] Room item '{entry.Id}' requires a stock item template with plain ItemInfo.");
                    continue;
                }
                var info = CustomItemBuilder.CloneItemInfo(stock);
                info.fullName = entry.Name;
                info.description = entry.Description;
                info.weight = entry.Weight;
                info.value = entry.Value;
                info.combineable = entry.Combineable;
                // A room item is spawned by its declaring mod and stays out of native random loot.
                info.SetTags();
                var sprite = entry.Image == null ? null : source.Images[entry.Image].Sprite;
                var custom = new CustomItem(entry.Id, entry.Owner, info, sprite, template, null, null, null, null);
                _catalog.Add(entry.Id, info);
                Installed.Add(entry.Id, custom);
            }
        }

        internal static bool TryGetItem(string id, out CustomItem item)
        {
            item = null;
            return id != null && Installed.TryGetValue(id, out item) &&
                Item.GlobalItems?.TryGetValue(id, out var info) == true && ReferenceEquals(info, item.Info);
        }

        internal static void InstallSharedItem(CustomItem item)
        {
            _catalog[item.Id] = item.Info;
            Installed[item.Id] = item;
        }

        internal static void RemoveSharedItem(string id)
        {
            if (!Installed.TryGetValue(id, out var item)) return;
            if (_catalog?.TryGetValue(id, out var info) == true && ReferenceEquals(info, item.Info))
            {
                if (TogetherSession.IsRemoteClient && CclContentBackend.TryGetSharedItemSnapshot(id, out var fallback, out var owner) &&
                    string.Equals(owner, item.Owner, StringComparison.OrdinalIgnoreCase)) _catalog[id] = fallback;
                else _catalog.Remove(id);
            }
            Installed.Remove(id);
            UtilsCreatePatch.ForgetPreview(id);
        }

        internal static bool SharesRecipe(string id) => Local.Shares.ContainsKey((RoomContentKind.Recipe, id));
        internal static bool SharesItem(string id, string owner) =>
            Local.Shares.TryGetValue((RoomContentKind.Item, id), out var entry) &&
            string.Equals(entry.Owner, owner, StringComparison.OrdinalIgnoreCase);

        internal static IEnumerable<(string Owner, string Key, JObject Text)> RemoteLocale =>
            _remote == null ? Enumerable.Empty<(string, string, JObject)>() :
            _remote.Shares.Values.Where(entry => entry.Kind == RoomContentKind.Locale)
                .Select(entry => (entry.Owner, entry.Id, entry.Payload));

        internal static void PruneNativeLoot()
        {
            if (Installed.Count == 0 || ItemLootPool.pool == null) return;
            foreach (var ids in ItemLootPool.pool.Values)
                ids.RemoveAll(id => TryGetItem(id, out _));
        }

        internal static void ClearRemote()
        {
            var remote = _remote;
            if (remote == null) return;
            _remote = null;
            foreach (var entry in remote.Items.Values)
            {
                if (Local.Items.ContainsKey(entry.Address) || !Installed.TryGetValue(entry.Id, out var item)) continue;
                if (_catalog?.TryGetValue(item.Id, out var info) == true && ReferenceEquals(info, item.Info))
                    _catalog.Remove(item.Id);
                Installed.Remove(item.Id);
                UtilsCreatePatch.ForgetPreview(item.Id);
            }
            remote.Dispose();
            i18n.LocaleManager.PerformInjection();
        }

        private static bool ValidAddress(string address)
        {
            var segments = address?.Split(':');
            return segments?.Length == 2 && RoomModCompatibility.ValidGuid(segments[0]) &&
                RoomModCompatibility.ValidGuid(segments[1]);
        }

        private static string[] ReadLiquidOrder(JToken value)
        {
            if (value == null || value.Type == JTokenType.Null) return null;
            if (!(value is JArray array) || array.Count > 256 ||
                array.Any(entry => entry.Type != JTokenType.String || !RoomModCompatibility.ValidGuid((string)entry)))
                throw new InvalidDataException("Invalid Together room liquid table.");
            var order = array.Select(entry => (string)entry).ToArray();
            if (order.Distinct(StringComparer.Ordinal).Count() != order.Length)
                throw new InvalidDataException("Duplicate Together room liquid slots.");
            return order;
        }

        private sealed class Content : IDisposable
        {
            internal readonly Dictionary<string, (int Version, JToken Value)> Data = new Dictionary<string, (int, JToken)>();
            internal readonly Dictionary<string, Image> Images = new Dictionary<string, Image>();
            internal readonly Dictionary<string, ItemEntry> Items = new Dictionary<string, ItemEntry>();
            internal readonly Dictionary<(RoomContentKind, string), RoomDefinition> Shares =
                new Dictionary<(RoomContentKind, string), RoomDefinition>();
            private readonly List<Action> _cleanup = new List<Action>();
            private readonly HashSet<string> _sharedItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal int Count => Data.Count + Images.Count + Items.Count + Shares.Count;

            internal void InstallLiquids()
            {
                foreach (var entry in Shares.Values.Where(entry => entry.Kind == RoomContentKind.Liquid)) TryInstall(entry);
            }

            internal void Install()
            {
                foreach (var entry in Shares.Values.Where(entry => entry.Kind != RoomContentKind.Item && entry.Kind != RoomContentKind.Liquid)
                    .OrderBy(entry => entry.Kind))
                    TryInstall(entry);
            }

            internal void AddCleanup(Action undo)
            {
                if (undo != null) _cleanup.Add(undo);
            }

            internal void TryInstall(RoomDefinition entry)
            {
                try
                {
                    var undo = entry.Install(key => Images.TryGetValue(key, out var image) ? image.Sprite : null);
                    if (undo != null && (entry.Kind != RoomContentKind.Item || _sharedItems.Add(entry.Id))) _cleanup.Add(undo);
                }
                catch (Exception error) when (error is ArgumentException || error is InvalidDataException ||
                    error is InvalidOperationException || error is Newtonsoft.Json.JsonException || error is OverflowException)
                {
                    ScavLibPlugin.Log?.LogWarning($"[ScavLib] Skipped room {entry.Kind} '{entry.Id}': {error.Message}");
                }
            }

            public void Dispose()
            {
                for (int i = _cleanup.Count - 1; i >= 0; i--)
                    try { _cleanup[i](); }
                    catch (Exception error) { ModNetwork.LogFailure("remove room definition", error); }
                _cleanup.Clear();
                foreach (var image in Images.Values) image.Dispose();
                Images.Clear();
            }
        }

        private sealed class Image : IDisposable
        {
            private readonly byte[] _bytes;
            private readonly float _pixelsPerUnit;
            private readonly Vector2 _pivot;
            private Texture2D _texture;
            internal Sprite Sprite { get; private set; }
            internal int Pixels { get; }

            internal Image(byte[] bytes, float pixelsPerUnit, Vector2 pivot, Sprite source = null)
            {
                if (bytes == null || bytes.Length < 33 || bytes.Length > MaxImageBytes ||
                    !bytes.Take(8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
                    ReadBigEndian(bytes, 8) != 13 || ReadBigEndian(bytes, 12) != 0x49484452)
                    throw new InvalidDataException("Provide a PNG of at most 256 KiB.");
                uint width = ReadBigEndian(bytes, 16), height = ReadBigEndian(bytes, 20);
                if (width == 0 || height == 0 || width > MaxImageSide || height > MaxImageSide)
                    throw new InvalidDataException("Room images must be between 1 and 512 pixels on each side.");
                if (!AssetCache.Finite(pixelsPerUnit) || pixelsPerUnit < 1f || pixelsPerUnit > 4096f ||
                    !(pivot.x >= 0f && pivot.x <= 1f && pivot.y >= 0f && pivot.y <= 1f))
                    throw new InvalidDataException("Invalid room sprite scale or pivot.");
                _bytes = bytes; _pixelsPerUnit = pixelsPerUnit; _pivot = pivot;
                Pixels = (int)(width * height);
                Sprite = source;
            }

            private static uint ReadBigEndian(byte[] bytes, int start) => ((uint)bytes[start] << 24) |
                ((uint)bytes[start + 1] << 16) | ((uint)bytes[start + 2] << 8) | bytes[start + 3];

            internal JArray Write() => new JArray(Convert.ToBase64String(_bytes), _pixelsPerUnit, _pivot.x, _pivot.y);

            internal static Image Read(JToken value)
            {
                if (!(value is JArray array) || array.Count != 4 || array[0].Type != JTokenType.String ||
                    ((string)array[0]).Length > (MaxImageBytes + 2) / 3 * 4 || !Numeric(array[1]) || !Numeric(array[2]) || !Numeric(array[3]))
                    throw new InvalidDataException("Invalid room sprite fields.");
                return new Image(Convert.FromBase64String((string)array[0]), (float)array[1], new Vector2((float)array[2], (float)array[3]));
            }

            internal void Load()
            {
                _texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
                try
                {
                    if (!ImageConversion.LoadImage(_texture, _bytes) || _texture.width * _texture.height != Pixels)
                        throw new InvalidDataException("Cannot decode the room PNG.");
                    Sprite = Sprite.Create(_texture, new Rect(0, 0, _texture.width, _texture.height), _pivot, _pixelsPerUnit);
                }
                catch { Dispose(); throw; }
            }

            public void Dispose()
            {
                if (Sprite != null) Object.Destroy(Sprite);
                if (_texture != null) Object.Destroy(_texture);
                Sprite = null;
                _texture = null;
            }
        }

        private static bool Numeric(JToken token) => token.Type == JTokenType.Integer || token.Type == JTokenType.Float;

        private sealed class ItemEntry
        {
            internal ItemEntry(string address, ItemTemplate template, string name, string description, float weight,
                int value, string imageKey, bool combineable)
            {
                if (!ValidAddress(address) || !Enum.IsDefined(typeof(ItemTemplate), template) ||
                    string.IsNullOrWhiteSpace(name) || name.Length > 100 || description == null || description.Length > 600 ||
                    !AssetCache.Finite(weight) || weight < 0 || weight > 1000 || value < 0 ||
                    (imageKey != null && !RoomModCompatibility.ValidGuid(imageKey)))
                    throw new InvalidDataException($"Invalid fields for room item '{address}'.");
                Address = address;
                Owner = address.Substring(0, address.IndexOf(':'));
                Id = address.Replace(':', '_');
                Template = template;
                Name = name;
                Description = description;
                Weight = weight;
                Value = value;
                Image = imageKey == null ? null : Owner + ":" + imageKey;
                Combineable = combineable;
            }

            internal string Address { get; }
            internal string Owner { get; }
            internal string Id { get; }
            internal ItemTemplate Template { get; }
            internal string Name { get; }
            internal string Description { get; }
            internal float Weight { get; }
            internal int Value { get; }
            internal string Image { get; }
            internal bool Combineable { get; }

            internal JArray Write() => new JArray(Template.ToString(), Name, Description, Weight, Value,
                Image?.Substring(Owner.Length + 1), Combineable);

            internal static ItemEntry Read(string address, JToken value)
            {
                if (!(value is JArray array) || array.Count != 7 || array[0].Type != JTokenType.String ||
                    !Enum.TryParse((string)array[0], out ItemTemplate template) || array[1].Type != JTokenType.String ||
                    array[2].Type != JTokenType.String || !Numeric(array[3]) || array[4].Type != JTokenType.Integer ||
                    !int.TryParse(array[4].ToString(), out int price) ||
                    (array[5].Type != JTokenType.Null && array[5].Type != JTokenType.String) || array[6].Type != JTokenType.Boolean)
                    throw new InvalidDataException($"Invalid room item definition '{address}'.");
                return new ItemEntry(address, template, (string)array[1], (string)array[2], (float)array[3], price,
                    (string)array[5], (bool)array[6]);
            }
        }
    }
}
