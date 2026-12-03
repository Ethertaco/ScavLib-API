using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ScavLib.assets
{
    internal static class AsepriteAssets
    {
        private static readonly Dictionary<(Assembly, string), AsepriteDocument> Documents =
            new Dictionary<(Assembly, string), AsepriteDocument>();
        private static readonly Dictionary<(AsepriteDocument, int), Texture2D> Textures =
            new Dictionary<(AsepriteDocument, int), Texture2D>();
        private static readonly Dictionary<(Texture2D, float, Vector2), Sprite> Sprites =
            new Dictionary<(Texture2D, float, Vector2), Sprite>();

        internal static (SpriteAnimationFrame[] Frames, bool Loop) Load(AssetBytes source, string tag, float ppu, Vector2 pivot)
        {
            if (!AssetCache.Finite(ppu) || ppu <= 0f)
                throw new AssetIssue("InvalidSprite", "pixelsPerUnit", "Pixels per unit must be finite and positive.");
            if (!(pivot.x >= 0f && pivot.x <= 1f && pivot.y >= 0f && pivot.y <= 1f))
                throw new AssetIssue("InvalidSprite", "pivot", "Pivot coordinates must be between zero and one.");
            try
            {
                var key = source.Identify(out string path);
                if (!Documents.TryGetValue(key, out var document))
                {
                    using (var stream = source.Open(path)) document = AsepriteDocument.Read(stream);
                    Documents.Add(key, document);
                }
                if (document.Width > SystemInfo.maxTextureSize || document.Height > SystemInfo.maxTextureSize)
                    throw new InvalidDataException("The canvas exceeds Unity's texture size limit.");
                int[] order = document.Order(tag, out bool loop);
                var frames = new SpriteAnimationFrame[order.Length];
                for (int i = 0; i < order.Length; i++)
                    frames[i] = new SpriteAnimationFrame(GetSprite(document, order[i], ppu, pivot), document.DurationMs(order[i]));
                return (frames, loop);
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is OverflowException || ex is UnityException)
            {
                throw new AssetIssue("InvalidAseprite", source.Field, $"'{source.Name}': {ex.Message}");
            }
        }

        private static Sprite GetSprite(AsepriteDocument document, int frame, float ppu, Vector2 pivot)
        {
            var key = (document, frame);
            if (!Textures.TryGetValue(key, out var texture) || texture == null)
            {
                var pixels = document.Render(frame);
                texture = new Texture2D(document.Width, document.Height, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
                try
                {
                    texture.SetPixels32(pixels);
                    texture.Apply();
                    Textures[key] = texture;
                }
                catch
                {
                    Object.Destroy(texture);
                    throw;
                }
            }
            var spriteKey = (texture, ppu, pivot);
            if (!Sprites.TryGetValue(spriteKey, out var sprite) || sprite == null)
            {
                sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), pivot, ppu, 0, SpriteMeshType.FullRect);
                Sprites[spriteKey] = sprite;
            }
            return sprite;
        }
    }
}
