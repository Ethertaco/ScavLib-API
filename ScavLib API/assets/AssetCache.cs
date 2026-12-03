using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ScavLib.assets
{
    internal sealed class AssetBytes
    {
        private readonly string _directory;
        private readonly Assembly _assembly;
        private readonly string _name;
        private readonly bool _embedded;

        internal AssetBytes(string directory, string path) { _directory = directory; _name = path; }
        internal AssetBytes(Assembly assembly, string name) { _embedded = true; _assembly = assembly; _name = name; }

        internal string Field => _embedded ? "resource" : "file";
        internal string Name => _name;

        internal (Assembly Assembly, string Source) Identify(out string path)
        {
            path = null;
            if (_embedded)
            {
                if (_assembly == null || string.IsNullOrWhiteSpace(_name))
                    throw new AssetIssue("InvalidResource", Field, "Provide the embedded resource's assembly and manifest name.");
                return (_assembly, _name);
            }
            if (string.IsNullOrWhiteSpace(_name) || Path.IsPathRooted(_name))
                throw new AssetIssue("InvalidFile", Field, "Provide a path relative to the mod directory.");
            try
            {
                string root = _directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                path = Path.GetFullPath(Path.Combine(root, _name));
                bool windows = Path.DirectorySeparatorChar == '\\';
                if (!path.StartsWith(root, windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
                    path.Length == root.Length)
                    throw new AssetIssue("InvalidFile", Field, $"Path '{_name}' must name a file inside the mod directory.");
                return (null, windows ? path.ToUpperInvariant() : path);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException)
            {
                throw new AssetIssue("InvalidFile", Field, $"Invalid asset path '{_name}': {ex.Message}");
            }
        }

        internal Stream Open(string path)
        {
            try
            {
                if (!_embedded) return System.IO.File.OpenRead(path);
                return _assembly.GetManifestResourceStream(_name) ??
                    throw new AssetIssue("MissingResource", Field, $"Embedded resource '{_name}' was not found in '{_assembly.GetName().Name}'.");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                throw new AssetIssue("UnreadableAsset", Field, $"Could not read '{_name}': {ex.Message}");
            }
        }

        internal byte[] Read(string path)
        {
            using (var stream = Open(path))
            using (var buffer = new MemoryStream())
            {
                stream.CopyTo(buffer);
                return buffer.ToArray();
            }
        }
    }

    internal static class AssetCache
    {
        private static readonly Dictionary<(Assembly, string), Texture2D> Textures = new Dictionary<(Assembly, string), Texture2D>();
        private static readonly Dictionary<(Texture2D, float, Vector2), Sprite> Sprites =
            new Dictionary<(Texture2D, float, Vector2), Sprite>();
        private static readonly Dictionary<(Assembly, string), AudioClip> AudioSources =
            new Dictionary<(Assembly, string), AudioClip>();
        private static readonly Dictionary<(AudioEncoding Encoding, string Digest), AudioClip> AudioByDigest =
            new Dictionary<(AudioEncoding, string), AudioClip>();
        private static readonly Dictionary<(Assembly, string), AssetBundle> BundleSources =
            new Dictionary<(Assembly, string), AssetBundle>();
        private static readonly Dictionary<string, AssetBundle> BundlesByDigest = new Dictionary<string, AssetBundle>(StringComparer.Ordinal);
        private static readonly Dictionary<(AssetBundle, string, Type), Object> BundleAssets =
            new Dictionary<(AssetBundle, string, Type), Object>();
        internal static long BundleRevision { get; private set; }

        internal static Texture2D Texture(AssetBytes source)
        {
            var key = source.Identify(out string path);
            if (Textures.TryGetValue(key, out var found) && found != null) return found;
            var texture = DecodeTexture(source.Read(path), source.Field, source.Name);
            Textures[key] = texture;
            return texture;
        }

        private static Texture2D DecodeTexture(byte[] bytes, string field, string name)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            try
            {
                if (!ImageConversion.LoadImage(texture, bytes))
                    throw new AssetIssue("InvalidImage", field, $"'{name}' is not a readable PNG or JPEG image.");
            }
            catch
            {
                Object.Destroy(texture);
                throw;
            }
            return texture;
        }

        internal static Sprite Sprite(AssetBytes source, float ppu, Vector2 pivot)
        {
            CheckSpriteOptions(ppu, pivot);
            var texture = Texture(source);
            var key = (texture, ppu, pivot);
            if (Sprites.TryGetValue(key, out var found) && found != null) return found;
            var sprite = CreateSprite(texture, ppu, pivot);
            Sprites[key] = sprite;
            return sprite;
        }

        internal static Sprite Sprite(byte[] image, float ppu, Vector2 pivot)
        {
            CheckSpriteOptions(ppu, pivot);
            return CreateSprite(DecodeTexture(image, "bytes", "Image"), ppu, pivot);
        }

        private static Sprite CreateSprite(Texture2D texture, float ppu, Vector2 pivot) =>
            UnityEngine.Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), pivot, ppu);

        internal static void CheckSpriteOptions(float ppu, Vector2 pivot)
        {
            if (!Finite(ppu) || ppu <= 0f)
                throw new AssetIssue("InvalidSprite", "pixelsPerUnit", "Pixels per unit must be finite and positive.");
            if (!Finite(pivot.x) || !Finite(pivot.y) || pivot.x < 0f || pivot.x > 1f || pivot.y < 0f || pivot.y > 1f)
                throw new AssetIssue("InvalidSprite", "pivot", "Pivot coordinates must be between zero and one.");
        }

        internal static byte[] EncodeSpritePng(Sprite sprite)
        {
            var source = sprite.texture;
            var rect = sprite.rect;
            int width = (int)rect.width, height = (int)rect.height;
            var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
            var previous = RenderTexture.active;
            var copy = new Texture2D(width, height, TextureFormat.RGBA32, false);
            try
            {
                Graphics.Blit(source, target, new Vector2(rect.width / source.width, rect.height / source.height),
                    new Vector2(rect.x / source.width, rect.y / source.height));
                RenderTexture.active = target;
                copy.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                return copy.EncodeToPNG();
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.Destroy(copy);
            }
        }

        internal static AudioClip Audio(AssetBytes source)
        {
            var key = source.Identify(out string path);
            if (AudioSources.TryGetValue(key, out var cached) && cached != null) return cached;
            var encoding = AudioImporter.GetEncoding(source);

            using (var input = source.Open(path))
            {
                if (input.Length > AudioImporter.MaxSourceBytes)
                    throw new AssetIssue("AudioTooLarge", source.Field, $"'{source.Name}' exceeds the 256 MiB audio source limit.");
                string digest;
                using (var hash = SHA256.Create()) digest = Convert.ToBase64String(hash.ComputeHash(input));
                var content = (encoding, digest);
                if (!AudioByDigest.TryGetValue(content, out var clip) || clip == null)
                {
                    input.Position = 0;
                    clip = AudioImporter.Load(source, encoding, input);
                    AudioByDigest[content] = clip;
                }
                AudioSources[key] = clip;
                return clip;
            }
        }

        internal static AssetBundle Bundle(AssetBytes source)
        {
            var key = source.Identify(out string path);
            if (BundleSources.TryGetValue(key, out var found) && found != null) return found;
            // Unity refuses to open a second copy of an already loaded bundle.
            // Share identical bundle bytes, even when one copy is embedded and another is on disk.
            byte[] data = path == null ? source.Read(path) : null;
            string digest;
            using (var hash = SHA256.Create())
            using (var stream = data == null ? source.Open(path) : new MemoryStream(data, writable: false))
                digest = Convert.ToBase64String(hash.ComputeHash(stream));
            if (!BundlesByDigest.TryGetValue(digest, out var bundle) || bundle == null)
            {
                bundle = data != null ? AssetBundle.LoadFromMemory(data) : AssetBundle.LoadFromFile(path);
                if (bundle == null)
                    throw new AssetIssue("InvalidBundle", source.Field, $"Unity could not open AssetBundle '{source.Name}'. Check its format, platform and internal name.");
                BundlesByDigest[digest] = bundle;
            }
            BundleSources[key] = bundle;
            return bundle;
        }

        internal static T BundleAsset<T>(AssetBundle bundle, string bundleName, string assetName) where T : Object
        {
            if (string.IsNullOrWhiteSpace(assetName) || assetName != assetName.Trim())
                throw new AssetIssue("InvalidAssetName", "assetName", "Provide the name or path of the asset inside the bundle.");
            var key = (bundle, assetName.ToLowerInvariant(), typeof(T));
            if (BundleAssets.TryGetValue(key, out var found) && found != null) return (T)found;
            var asset = bundle.LoadAsset<T>(assetName);
            if (asset == null)
                throw new AssetIssue("MissingBundleAsset", "assetName", $"Bundle '{bundleName}' has no asset '{assetName}' of type {typeof(T).Name}.");
            BundleAssets[key] = asset;
            return asset;
        }

        internal static void InvalidateBundle(AssetBytes source)
        {
            var key = source.Identify(out _);
            if (!BundleSources.TryGetValue(key, out var bundle)) return;
            // Identical files and embedded resources may share one Unity container.
            if (bundle) bundle.Unload(unloadAllLoadedObjects: false);
            foreach (var alias in BundleSources.Where(pair => ReferenceEquals(pair.Value, bundle)).Select(pair => pair.Key).ToArray())
                BundleSources.Remove(alias);
            foreach (var digest in BundlesByDigest.Where(pair => ReferenceEquals(pair.Value, bundle)).Select(pair => pair.Key).ToArray())
                BundlesByDigest.Remove(digest);
            InvalidateBundleAssets(bundle);
        }

        internal static void InvalidateBundleAssets(AssetBundle bundle)
        {
            foreach (var asset in BundleAssets.Keys.Where(entry => ReferenceEquals(entry.Item1, bundle)).ToArray())
                BundleAssets.Remove(asset);
            BundleRevision++;
        }

        internal static bool Finite(float number) => !float.IsNaN(number) && !float.IsInfinity(number);
    }
}
