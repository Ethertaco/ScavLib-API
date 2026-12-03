using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ScavLib.input
{
    internal static class KeyIconSprites
    {
        private const string KeyPrefix = "Key_";
        private const int FontSize = 14;
        private const int Padding = 4;
        private const string Characters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 ";
        private static readonly Dictionary<KeyCode, Sprite> Loaded = new Dictionary<KeyCode, Sprite>();
        private static readonly Dictionary<KeyCode, Sprite> Generated = new Dictionary<KeyCode, Sprite>();
        private static int _scene = int.MinValue;
        private static GlyphAtlas _atlas;

        internal static Sprite Get(KeyCode key)
        {
            if (key == KeyCode.None || !Enum.IsDefined(typeof(KeyCode), key)) return null;
            assets.ModAssets.RequireGameThread();
            RefreshLoadedIcons();
            if (Loaded.TryGetValue(key, out var sprite) && sprite) return sprite;
            if (Generated.TryGetValue(key, out sprite) && sprite) return sprite;

            string name = key.ToString();
            string label = name.Length == 6 && name.StartsWith("Alpha", StringComparison.Ordinal)
                ? name.Substring(5) : name.ToUpperInvariant();
            sprite = Draw(label, "SLA Key " + name);
            Generated[key] = sprite;
            return sprite;
        }

        private static void RefreshLoadedIcons()
        {
            int scene = SceneManager.GetActiveScene().handle;
            if (_scene == scene) return;
            Loaded.Clear();
            foreach (var sprite in Resources.FindObjectsOfTypeAll<Sprite>())
            {
                if (!sprite || !sprite.name.StartsWith(KeyPrefix, StringComparison.Ordinal)) continue;
                string name = sprite.name.Substring(KeyPrefix.Length);
                if (Enum.TryParse(name, out KeyCode key) && name == key.ToString() && !Loaded.ContainsKey(key))
                    Loaded.Add(key, sprite);
            }
            _scene = scene;
        }

        private static Sprite Draw(string label, string name)
        {
            var atlas = _atlas ?? (_atlas = new GlyphAtlas());
            int advance = 0, left = 0, right = 0, bottom = 0, top = 0;
            foreach (char letter in label)
            {
                var glyph = atlas.Glyphs[letter];
                left = Mathf.Min(left, advance + glyph.minX);
                right = Mathf.Max(right, advance + glyph.maxX);
                bottom = Mathf.Min(bottom, glyph.minY);
                top = Mathf.Max(top, glyph.maxY);
                advance += glyph.advance;
            }
            int glyphWidth = Mathf.Max(advance, right) - left;
            int glyphHeight = top - bottom;
            int width = Mathf.Max(22, glyphWidth + 2 * Padding);
            int height = Mathf.Max(22, glyphHeight + 2 * Padding);
            var pixels = new Color32[width * height];
            var edge = new Color32(118, 131, 149, 255);
            var face = new Color32(28, 33, 44, 255);
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                pixels[y * width + x] = x == 0 || x == width - 1 || y == 0 || y == height - 1 ? edge : face;

            int cursor = (width - glyphWidth) / 2 - left;
            int baseline = (height - glyphHeight) / 2 - bottom;
            foreach (char letter in label)
            {
                var glyph = atlas.Glyphs[letter];
                atlas.Paint(glyph, pixels, width, cursor, baseline);
                cursor += glyph.advance;
            }

            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                name = name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave
            };
            texture.SetPixels32(pixels);
            texture.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            var sprite = Sprite.Create(texture, new Rect(0f, 0f, width, height), new Vector2(0.5f, 0.5f), 16f);
            sprite.name = name;
            sprite.hideFlags = HideFlags.DontSave;
            return sprite;
        }

        private sealed class GlyphAtlas
        {
            internal readonly Dictionary<char, CharacterInfo> Glyphs = new Dictionary<char, CharacterInfo>();
            private readonly int _width, _height;
            private readonly Color32[] _pixels;

            internal GlyphAtlas()
            {
                var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                font.RequestCharactersInTexture(Characters, FontSize);
                foreach (char letter in Characters)
                    if (font.GetCharacterInfo(letter, out var info, FontSize)) Glyphs.Add(letter, info);

                var source = font.material.mainTexture;
                _width = source.width;
                _height = source.height;
                if (source is Texture2D texture && texture.isReadable)
                {
                    _pixels = texture.GetPixels32();
                    return;
                }

                // Dynamic font atlases can be GPU-only. Read the glyph sheet once.
                var previous = RenderTexture.active;
                var render = RenderTexture.GetTemporary(_width, _height, 0, RenderTextureFormat.ARGB32);
                var copy = new Texture2D(_width, _height, TextureFormat.RGBA32, false);
                try
                {
                    Graphics.Blit(source, render);
                    RenderTexture.active = render;
                    copy.ReadPixels(new Rect(0f, 0f, _width, _height), 0, 0, false);
                    _pixels = copy.GetPixels32();
                }
                finally
                {
                    RenderTexture.active = previous;
                    RenderTexture.ReleaseTemporary(render);
                    UnityEngine.Object.Destroy(copy);
                }
            }

            internal void Paint(CharacterInfo glyph, Color32[] pixels, int stride, int xOffset, int yOffset)
            {
                int width = glyph.maxX - glyph.minX, height = glyph.maxY - glyph.minY;
                var horizontal = glyph.uvBottomRight - glyph.uvBottomLeft;
                var vertical = glyph.uvTopLeft - glyph.uvBottomLeft;
                var text = new Color32(239, 244, 250, 255);
                for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    var uv = glyph.uvBottomLeft + horizontal * ((x + .5f) / width) + vertical * ((y + .5f) / height);
                    int sourceX = Mathf.Clamp(Mathf.FloorToInt(uv.x * _width), 0, _width - 1);
                    int sourceY = Mathf.Clamp(Mathf.FloorToInt(uv.y * _height), 0, _height - 1);
                    int dest = (yOffset + glyph.minY + y) * stride + xOffset + glyph.minX + x;
                    pixels[dest] = Color32.Lerp(pixels[dest], text, _pixels[sourceY * _width + sourceX].a / 255f);
                }
            }
        }
    }
}
