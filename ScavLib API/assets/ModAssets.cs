using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using BepInEx;
using ScavLib.content;
using ScavLib.world;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ScavLib.assets
{
    /// <summary>Declares assets with IDs belonging to one mod. Relative paths are resolved from the mod's directory.</summary>
    public sealed class ModAssets
    {
        private static readonly Dictionary<(string Owner, string Id), object> Registered =
            new Dictionary<(string, string), object>();
        private static readonly Dictionary<(string Owner, string Id), ModBundle> Bundles =
            new Dictionary<(string, string), ModBundle>();
        private static int _gameThread;
        private readonly string _directory;
        private readonly Assembly _assembly;

        private ModAssets(string owner, string directory, Assembly assembly)
        {
            Owner = ContentRegistrationResult.ResolveOwner(owner);
            _directory = Path.GetFullPath(directory);
            _assembly = assembly;
        }

        public string Owner { get; }

        public static ModAssets For(BaseUnityPlugin plugin)
        {
            if (plugin == null) throw new ArgumentNullException(nameof(plugin));
            return For(plugin.Info.Metadata.GUID, Path.GetDirectoryName(plugin.Info.Location), plugin.GetType().Assembly);
        }

        public static ModAssets For(string owner, string directory, Assembly resourceAssembly = null) =>
            new ModAssets(owner, directory, resourceAssembly);

        public ModAsset<Texture2D> TextureFile(string id, string relativePath) =>
            Texture(id, File(relativePath));

        public ModAsset<Texture2D> EmbeddedTexture(string id, string resourceName) =>
            Texture(id, Embedded(resourceName));

        public ModAsset<Sprite> SpriteFile(string id, string relativePath, float pixelsPerUnit = 8f, Vector2? pivot = null) =>
            Sprite(id, File(relativePath), pixelsPerUnit, pivot);

        public ModAsset<Sprite> EmbeddedSprite(string id, string resourceName, float pixelsPerUnit = 8f, Vector2? pivot = null) =>
            Sprite(id, Embedded(resourceName), pixelsPerUnit, pivot);

        public ModAsset<Sprite> SpriteBytes(string id, byte[] encodedImage, float pixelsPerUnit = 8f, Vector2? pivot = null)
        {
            if (encodedImage == null) throw new ArgumentNullException(nameof(encodedImage));
            var bytes = (byte[])encodedImage.Clone();
            return new ModAsset<Sprite>(Owner, id,
                () => AssetCache.Sprite(bytes, pixelsPerUnit, pivot ?? new Vector2(.5f, .5f)));
        }

        public Stream OpenEmbedded(string resourceName)
        {
            var resource = Embedded(resourceName);
            resource.Identify(out _);
            return resource.Open(null);
        }

        public string ReadEmbeddedText(string resourceName)
        {
            using (var reader = new StreamReader(OpenEmbedded(resourceName))) return reader.ReadToEnd();
        }

        /// <summary>Declares a direct audio clip from a mod-relative WAV, AIFF, MPEG audio or Ogg Vorbis file.</summary>
        public ModAsset<AudioClip> AudioFile(string id, string relativePath) => Audio(id, File(relativePath));

        /// <summary>Declares a direct audio clip from the mod's assembly. The manifest name supplies the audio extension.</summary>
        public ModAsset<AudioClip> EmbeddedAudio(string id, string resourceName) => Audio(id, Embedded(resourceName));

        public ModBundle BundleFile(string relativePath) => new ModBundle(this, File(relativePath));

        public ModBundle EmbeddedBundle(string resourceName) => new ModBundle(this, Embedded(resourceName));

        /// <summary>Assigns an owner-scoped ID to a file bundle.</summary>
        public ModBundle BundleFile(string id, string relativePath) => BundleFile(relativePath).Register(id);

        /// <summary>Assigns an owner-scoped ID to an embedded bundle.</summary>
        public ModBundle EmbeddedBundle(string id, string resourceName) => EmbeddedBundle(resourceName).Register(id);

        /// <summary>Indexes an already loaded bundle. Its original loader keeps ownership of the Unity container.</summary>
        public ModBundle LoadedBundle(string id, AssetBundle bundle)
        {
            RequireGameThread();
            if (!bundle) throw new ArgumentNullException(nameof(bundle));
            return new ModBundle(this, bundle).Register(id);
        }

        /// <summary>Imports a versioned SLA structure JSON file relative to this mod's directory.</summary>
        public WorldStructureBuilder StructureFile(string id, string relativePath) =>
            WorldStructureJson.Read(id, Owner, File(relativePath));

        /// <summary>Imports a versioned SLA structure JSON resource from this mod's assembly.</summary>
        public WorldStructureBuilder EmbeddedStructure(string id, string resourceName) =>
            WorldStructureJson.Read(id, Owner, Embedded(resourceName));

        /// <summary>Declares an animation from a .ase or .aseprite file. Omit the tag for the full timeline.</summary>
        public SpriteAnimationBuilder AsepriteFile(string id, string path, string tag = null, float pixelsPerUnit = 8f, Vector2? pivot = null) =>
            Aseprite(id, File(path), tag, pixelsPerUnit, pivot);

        /// <summary>Declares an animation from an embedded .ase or .aseprite resource.</summary>
        public SpriteAnimationBuilder EmbeddedAseprite(string id, string resourceName, string tag = null, float pixelsPerUnit = 8f, Vector2? pivot = null) =>
            Aseprite(id, Embedded(resourceName), tag, pixelsPerUnit, pivot);

        /// <summary>Reads PNG and JPEG frames by numeric suffix, then by filename. The optional prefix selects a sequence.</summary>
        public SpriteAnimationBuilder SpriteDirectory(string id, string relativePath, float framesPerSecond,
            string prefix = null, float pixelsPerUnit = 8f, Vector2? pivot = null)
        {
            if (!AssetCache.Finite(framesPerSecond) || framesPerSecond <= 0f) throw new ArgumentOutOfRangeException(nameof(framesPerSecond));
            return SpriteAnimationBuilder.Create(id, Owner).Import(() =>
            {
                File(relativePath).Identify(out string directory);
                if (!Directory.Exists(directory)) throw new AssetIssue("MissingDirectory", "directory", $"Frame directory '{relativePath}' was not found.");
                var files = Directory.EnumerateFiles(directory)
                    .Select(Path.GetFileName)
                    .Where(file => (prefix == null || file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) &&
                        new[] { ".png", ".jpg", ".jpeg" }.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                    .OrderBy(FrameNumber).ThenBy(name => name, StringComparer.Ordinal).ToArray();
                var frames = files.Select(file => new SpriteAnimationFrame(
                    AssetCache.Sprite(File(Path.Combine(relativePath, file)), pixelsPerUnit, pivot ?? new Vector2(.5f, .5f)),
                    1f / framesPerSecond)).ToArray();
                return (frames, true);
            });
        }

        private static long FrameNumber(string file)
        {
            string digits = Regex.Match(Path.GetFileNameWithoutExtension(file), @"[0-9]+$").Value;
            return long.TryParse(digits, out long value) ? value : long.MaxValue;
        }

        /// <summary>Slices a grid in reading order from the top-left corner of a texture.</summary>
        public static IReadOnlyList<Sprite> SliceSpriteSheet(Texture2D texture, Vector2Int frameSize,
            float pixelsPerUnit = 8f, Vector2? pivot = null)
        {
            RequireGameThread();
            if (!texture) throw new ArgumentNullException(nameof(texture));
            if (frameSize.x <= 0 || frameSize.y <= 0 || texture.width % frameSize.x != 0 || texture.height % frameSize.y != 0)
                throw new ArgumentException("The frame size must divide the texture into whole frames.", nameof(frameSize));
            var anchor = pivot ?? new Vector2(.5f, .5f);
            AssetCache.CheckSpriteOptions(pixelsPerUnit, anchor);
            var frames = new List<Sprite>();
            for (int y = texture.height - frameSize.y; y >= 0; y -= frameSize.y)
                for (int x = 0; x < texture.width; x += frameSize.x)
                    frames.Add(UnityEngine.Sprite.Create(texture, new Rect(x, y, frameSize.x, frameSize.y), anchor, pixelsPerUnit));
            return frames.AsReadOnly();
        }

        /// <summary>Resolves a prefab, sound, sprite or other Unity resource already in the base game.</summary>
        public ModAsset<T> GameResource<T>(string id, string resourcePath) where T : Object =>
            new ModAsset<T>(Owner, id, () =>
            {
                if (string.IsNullOrWhiteSpace(resourcePath))
                    throw new AssetIssue("MissingResource", "resource", "Provide a Unity Resources path.");
                var value = Resources.Load<T>(resourcePath);
                if (value == null)
                    throw new AssetIssue("MissingResource", "resource", $"Game resource '{resourcePath}' is unavailable as {typeof(T).Name}.");
                return value;
            });

        /// <summary>Gives a supplied Unity object a stable ID, including clips created by the mod.</summary>
        public ModAsset<T> Provided<T>(string id, T value) where T : Object => new ModAsset<T>(Owner, id, () => value);

        /// <summary>Gets a registered asset from its owner and ID.</summary>
        public static bool TryGet<T>(string owner, string id, out T value) where T : Object
        {
            RequireGameThread();
            value = null;
            return Registered.TryGetValue((ContentRegistrationResult.ResolveOwner(owner), id), out var entry) &&
                entry is ModAsset<T> definition && definition.TryLoad(out value, out _);
        }

        internal static IEnumerable<(string Id, Sprite Sprite)> RegisteredSprites(string owner)
        {
            foreach (var entry in Registered.OrderBy(pair => pair.Key.Id, StringComparer.Ordinal))
                if (string.Equals(entry.Key.Owner, owner, StringComparison.OrdinalIgnoreCase) &&
                    entry.Value is ModAsset<Sprite> asset && asset.TryLoad(out var sprite, out _))
                    yield return (entry.Key.Id, sprite);
        }

        public static bool TryGetBundle(string owner, string id, out ModBundle bundle)
        {
            RequireGameThread();
            return Bundles.TryGetValue((ContentRegistrationResult.ResolveOwner(owner), id), out bundle);
        }

        /// <summary>Forces the next access to re-read the bundle. Unity objects already in use remain valid.</summary>
        public static bool InvalidateBundle(string owner, string id)
        {
            if (!TryGetBundle(owner, id, out var bundle)) return false;
            bundle.Invalidate();
            return true;
        }

        /// <summary>Invalidates all of the owner's registered bundles, preserving Unity objects in use.</summary>
        public static int InvalidateBundles(string owner)
        {
            RequireGameThread();
            string id = ContentRegistrationResult.ResolveOwner(owner);
            var bundles = Bundles.Where(pair => pair.Key.Owner == id).Select(pair => pair.Value).ToArray();
            foreach (var bundle in bundles) bundle.Invalidate();
            return bundles.Length;
        }

        /// <summary>Releases the bundle ID and its published asset IDs. Loaded instances retain their assets.</summary>
        public static bool UnregisterBundle(string owner, string id)
        {
            if (!TryGetBundle(owner, id, out var bundle)) return false;
            bundle.Invalidate();
            Bundles.Remove((bundle.Owner, id));
            bundle.Retire();
            foreach (var asset in Registered.Where(pair => pair.Value is IBundleAsset owned && owned.Bundle == bundle)
                .Select(pair => pair.Key).ToArray()) Registered.Remove(asset);
            return true;
        }

        internal static void RegisterBundle(ModBundle bundle, string id)
        {
            RequireGameThread();
            if (!ContentRegistrationResult.IsSimpleId(bundle.Owner) || !ContentRegistrationResult.IsSimpleId(id))
                throw new ArgumentException("Use a mod GUID and an ASCII bundle ID.", nameof(id));
            var key = (bundle.Owner, id);
            if (Bundles.TryGetValue(key, out var previous) && !ReferenceEquals(bundle, previous))
                throw new InvalidOperationException($"Bundle '{bundle.Owner}:{id}' is already registered.");
            Bundles[key] = bundle;
        }

        internal static void Initialize() => _gameThread = Thread.CurrentThread.ManagedThreadId;

        internal static void RequireGameThread()
        {
            if (_gameThread != Thread.CurrentThread.ManagedThreadId)
                throw new InvalidOperationException("SLA assets must be used on the Unity main thread.");
        }

        internal static bool TryEntry(string owner, string id, out object entry) =>
            Registered.TryGetValue((owner, id), out entry);

        internal static void Publish<T>(ModAsset<T> asset) where T : Object => Registered[(asset.Owner, asset.Id)] = asset;

        internal AssetBytes File(string relativePath) => new AssetBytes(_directory, relativePath);
        internal AssetBytes Embedded(string name) => new AssetBytes(_assembly, name);

        private ModAsset<Texture2D> Texture(string id, AssetBytes source) =>
            new ModAsset<Texture2D>(Owner, id, () => AssetCache.Texture(source));

        private ModAsset<Sprite> Sprite(string id, AssetBytes source, float ppu, Vector2? pivot) =>
            new ModAsset<Sprite>(Owner, id, () => AssetCache.Sprite(source, ppu, pivot ?? new Vector2(.5f, .5f)));

        private ModAsset<AudioClip> Audio(string id, AssetBytes source) =>
            new ModAsset<AudioClip>(Owner, id, () => AssetCache.Audio(source));

        private SpriteAnimationBuilder Aseprite(string id, AssetBytes source, string tag, float ppu, Vector2? pivot) =>
            SpriteAnimationBuilder.Create(id, Owner).Import(() => AsepriteAssets.Load(source, tag, ppu, pivot ?? new Vector2(.5f, .5f)));
    }

    /// <summary>A typed declaration that can be preflighted, loaded or registered under its mod's ID.</summary>
    public sealed class ModAsset<T> : IBundleAsset where T : Object
    {
        private readonly Func<T> _load;
        private readonly ModBundle _bundle;
        private T _resolved;
        private long _bundleRevision;

        internal ModAsset(string owner, string id, Func<T> load, ModBundle bundle = null)
        {
            Owner = owner;
            Id = id;
            _load = load;
            _bundle = bundle;
        }

        public string Owner { get; }
        public string Id { get; }
        public ContentRegistrationResult RegistrationResult { get; private set; }
        internal bool IsPublished => ModAssets.TryEntry(Owner, Id, out var existing) && ReferenceEquals(existing, this);
        ModBundle IBundleAsset.Bundle => _bundle;

        /// <summary>Resolves the Unity object without publishing the ID. Successful loads are shared.</summary>
        public bool TryLoad(out T value, out string error)
        {
            ModAssets.RequireGameThread();
            var issue = Load(out value);
            error = issue?.Message;
            return issue == null;
        }

        public bool Register(out T value)
        {
            ModAssets.RequireGameThread();
            ContentReloadTransaction.RequirePublication();
            var issue = CheckIdentity() ?? Load(out _);
            value = null;
            if (issue != null)
            {
                RegistrationResult = ContentRegistrationResult.Failed("asset", Id, Owner, issue.Message, issue.Path, issue.Code);
                return false;
            }
            PublishLoaded();
            value = _resolved;
            return true;
        }

        internal void PublishLoaded()
        {
            ModAssets.Publish(this);
            RegistrationResult = ContentRegistrationResult.Registered.ForContent("asset", Id, Owner);
        }

        /// <summary>Registers the ID and returns the loaded object, or throws with the source diagnostic.</summary>
        public T Require()
        {
            if (Register(out var resource)) return resource;
            throw new InvalidOperationException(RegistrationResult.Error);
        }

        internal AssetIssue Check()
        {
            ModAssets.RequireGameThread();
            return CheckIdentity() ?? Load(out _);
        }

        internal ContentPreflightDefinition SnapshotForPreflight()
        {
            var issue = Check();
            return new ContentPreflightDefinition("asset", Id, Owner)
            {
                AlreadyAccepted = IsPublished,
                AssetReferences = new[] { (Owner, Id, "id", (object)this) },
                WorldIssues = issue == null ? Array.Empty<(string, string, string)>() :
                    new[] { (issue.Code, issue.Path, issue.Message) }
            };
        }

        private AssetIssue CheckIdentity()
        {
            if (!ContentRegistrationResult.IsSimpleId(Id))
                return new AssetIssue("InvalidId", "id", "Use a non-empty ASCII asset ID with letters, digits, dots, underscores or hyphens.");
            if (!ContentRegistrationResult.IsSimpleId(Owner))
                return new AssetIssue("InvalidOwner", "owner", "Provide the registering mod's ASCII GUID.");
            if (ModAssets.TryEntry(Owner, Id, out var existing) && !ReferenceEquals(this, existing))
                return new AssetIssue("IdConflict", "id", $"An asset already owns '{Owner}:{Id}'.");
            return null;
        }

        private AssetIssue Load(out T value)
        {
            value = null;
            try
            {
                if (_bundle != null && _bundle.IsRetired) throw new AssetIssue("BundleUnregistered", "bundle", "The asset's bundle was unregistered.");
                if (_resolved == null || (_bundle != null && _bundleRevision != AssetCache.BundleRevision))
                {
                    _resolved = _load();
                    _bundleRevision = AssetCache.BundleRevision;
                }
                value = _resolved;
                return value != null ? null : new AssetIssue("UnavailableResource", "asset", "Provide an available Unity object.");
            }
            catch (AssetIssue issue) { return issue; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                ex is ArgumentException || ex is InvalidOperationException || ex is UnityException)
            {
                return new AssetIssue("AssetLoadFailed", "asset", ex.Message);
            }
        }
    }

    internal interface IBundleAsset
    {
        ModBundle Bundle { get; }
    }

    /// <summary>A Unity AssetBundle source. Its container and loaded objects are shared across users of the same bundle.</summary>
    public sealed class ModBundle
    {
        private readonly ModAssets _assets;
        private readonly AssetBytes _source;
        private readonly AssetBundle _loaded;
        internal bool IsRetired { get; private set; }

        internal ModBundle(ModAssets assets, AssetBytes source) { _assets = assets; _source = source; }
        internal ModBundle(ModAssets assets, AssetBundle loaded) { _assets = assets; _loaded = loaded; }

        public string Owner => _assets.Owner;
        public string Id { get; private set; }

        public ModBundle Register(string id)
        {
            ContentReloadTransaction.RequirePublication();
            if (Id != null && Id != id) throw new InvalidOperationException("Use a separate handle to declare a bundle alias.");
            // Validate the source address before publishing the bundle ID.
            _source?.Identify(out _);
            ModAssets.RegisterBundle(this, id);
            Id = id;
            IsRetired = false;
            return this;
        }

        internal void Retire() => IsRetired = true;
        internal void Invalidate()
        {
            if (_source != null) AssetCache.InvalidateBundle(_source);
            else AssetCache.InvalidateBundleAssets(_loaded);
        }

        /// <summary>The cached Unity container. SLA retains ownership of this container.</summary>
        public AssetBundle Load()
        {
            ModAssets.RequireGameThread();
            if (IsRetired) throw new InvalidOperationException("The bundle was unregistered.");
            if (_source != null) return AssetCache.Bundle(_source);
            if (!_loaded) throw new InvalidOperationException("The original loader released this bundle.");
            return _loaded;
        }

        public ModAsset<T> Asset<T>(string id, string assetName) where T : Object =>
            new ModAsset<T>(_assets.Owner, id, () => AssetCache.BundleAsset<T>(Load(), _source?.Name ?? Id, assetName), this);

        /// <summary>Declares native character animation tracks from a JSON TextAsset in this bundle.</summary>
        public BodyAnimationPackBuilder BodyAnimations(string id, string manifestAssetName) =>
            BodyAnimationPackBuilder.Create(id, _assets.Owner).FromBundle(this, manifestAssetName);
    }

    internal sealed class AssetIssue : InvalidOperationException
    {
        internal AssetIssue(string code, string path, string message) : base(message) { Code = code; Path = path; }
        internal string Code { get; }
        internal string Path { get; }
    }
}
