using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ScavLib.assets
{
    internal sealed partial class AsepriteDocument
    {
        internal Color32[] Render(int index)
        {
            var pixels = new Color32[Width * Height];
            var frame = _frames[index];
            if (frame.Cels.Keys.Any(layer => layer >= _layers.Count))
                throw new InvalidDataException("A cel refers to a missing layer.");
            CompositeGroup(frame, pixels, 0, _layers.Count, 0);
            return pixels;
        }

        private void CompositeGroup(Frame frame, Color32[] target, int start, int end, int depth)
        {
            var entries = new List<(Layer Layer, Cel Cel, int Next)>();
            for (int i = start; i < end;)
            {
                var layer = _layers[i];
                if (layer.Level != depth) throw new InvalidDataException("Invalid layer hierarchy.");
                int next = i + 1;
                while (next < end && _layers[next].Level > depth) next++;
                if (next > i + 1 && layer.Kind != 1) throw new InvalidDataException("Only a group can contain layers.");
                frame.Cels.TryGetValue(i, out var cel);
                if ((layer.Flags & 1) != 0 && (layer.Flags & 64) == 0 && (cel != null || layer.Kind == 1))
                    entries.Add((layer, cel, next));
                i = next;
            }
            foreach (var entry in entries.OrderBy(item => item.Layer.Index + (item.Cel?.Z ?? 0)).ThenBy(item => item.Cel?.Z ?? 0))
            {
                var layer = entry.Layer;
                if (layer.Kind != 1)
                {
                    CompositeCel(frame, target, layer, entry.Cel);
                    continue;
                }
                if ((_flags & 2) == 0)
                    CompositeGroup(frame, target, layer.Index + 1, entry.Next, depth + 1);
                else
                {
                    if ((long)target.Length * 4 * (depth + 2) > MemoryLimit)
                        throw new InvalidDataException("Group compositing exceeds 128 MiB of temporary pixels.");
                    var group = new Color32[target.Length];
                    CompositeGroup(frame, group, layer.Index + 1, entry.Next, depth + 1);
                    for (int i = 0; i < group.Length; i++)
                        if (group[i].a != 0) target[i] = Blend(target[i], group[i], layer.Opacity, layer.Blend);
                }
            }
        }

        private void CompositeCel(Frame frame, Color32[] target, Layer layer, Cel cel)
        {
            var source = cel;
            var links = new HashSet<int>();
            while (source.Kind == 1)
            {
                int link = source.Link;
                if (link >= Count || !links.Add(link) || !_frames[link].Cels.TryGetValue(layer.Index, out source))
                    throw new InvalidDataException($"Layer '{layer.Name}' has a missing or circular linked cel.");
            }
            Tileset tiles = null;
            if (source.Kind == 3)
            {
                if (layer.Tileset >= _tilesets.Count || (tiles = _tilesets[(int)layer.Tileset]).Pixels == null)
                    throw new InvalidDataException($"Layer '{layer.Name}' needs an embedded tileset.");
            }
            if (source.Data == null || (layer.Kind != 0 && layer.Kind != 2))
                throw new InvalidDataException($"Layer '{layer.Name}' contains an unsupported cel.");

            float opacity = cel.Alpha * (((_flags & 1) != 0) ? layer.Opacity : 1f);
            long width = (long)source.Width * (tiles?.Width ?? 1);
            long height = (long)source.Height * (tiles?.Height ?? 1);
            bool background = (layer.Flags & 8) != 0;
            for (int y = Math.Max(0, cel.Y); y < Math.Min(Height, cel.Y + height); y++)
            for (int x = Math.Max(0, cel.X); x < Math.Min(Width, cel.X + width); x++)
            {
                int xCel = x - cel.X, yCel = y - cel.Y;
                Color32 color = tiles == null
                    ? ReadPixel(source.Data, (yCel * source.Width + xCel) * _bytesPerPixel, frame.Palette, background)
                    : ReadTilePixel(tiles, source, xCel, yCel, frame.Palette, background);
                if (color.a == 0) continue;
                int index = (Height - y - 1) * Width + x;
                target[index] = Blend(target[index], color, opacity, layer.Blend);
            }
        }

        private Color32 ReadPixel(byte[] bytes, int i, Color32[] palette, bool background)
        {
            if (_bytesPerPixel == 4) return new Color32(bytes[i], bytes[i + 1], bytes[i + 2], bytes[i + 3]);
            if (_bytesPerPixel == 2) return new Color32(bytes[i], bytes[i], bytes[i], bytes[i + 1]);
            return bytes[i] == _transparentIndex && !background ? default : palette[bytes[i]];
        }

        private Color32 ReadTilePixel(Tileset tiles, Cel cel, int x, int y, Color32[] palette, bool background)
        {
            int i = (y / tiles.Height * cel.Width + x / tiles.Width) * 4;
            uint tile = cel.Data[i] | ((uint)cel.Data[i + 1] << 8) | ((uint)cel.Data[i + 2] << 16) | ((uint)cel.Data[i + 3] << 24);
            uint tileIndex = tile & cel.IdMask;
            if (tiles.ZeroIsEmpty ? tileIndex == 0 : tile == uint.MaxValue) return default;
            if (tileIndex >= tiles.Count) throw new InvalidDataException("A tilemap cell references a missing tile.");
            x %= tiles.Width;
            y %= tiles.Height;
            if ((tile & cel.FlipX) != 0) x = tiles.Width - 1 - x;
            if ((tile & cel.FlipY) != 0) y = tiles.Height - 1 - y;
            if ((tile & cel.FlipDiagonal) != 0)
            {
                if (tiles.Width != tiles.Height) throw new InvalidDataException("Diagonal flips require square tiles.");
                int swap = x; x = y; y = swap;
            }
            int offset = (((int)tileIndex * tiles.Height + y) * tiles.Width + x) * _bytesPerPixel;
            return ReadPixel(tiles.Pixels, offset, palette, background);
        }

        private static Color32 Blend(Color32 canvas, Color32 cel, float opacity, int mode)
        {
            float b = canvas.a / 255f, s = cel.a / 255f * opacity;
            if (s <= 0f) return canvas;
            float alpha = s + b * (1f - s);
            var bottom = new Vector3(canvas.r, canvas.g, canvas.b) / 255f;
            var top = new Vector3(cel.r, cel.g, cel.b) / 255f;
            Vector3 mixed = top;
            if (b > 0f && mode != 0)
                mixed = mode >= 12 && mode <= 15 ? BlendHsl(bottom, top, mode) :
                    new Vector3(BlendChannel(bottom.x, top.x, mode), BlendChannel(bottom.y, top.y, mode), BlendChannel(bottom.z, top.z, mode));
            var result = (top * (s * (1f - b)) + mixed * (s * b) + bottom * (b * (1f - s))) / alpha;
            return new Color32(Channel(result.x), Channel(result.y), Channel(result.z), Channel(alpha));
        }

        private static byte Channel(float value) => (byte)Mathf.RoundToInt(Mathf.Clamp01(value) * 255f);

        private static float BlendChannel(float b, float s, int mode)
        {
            switch (mode)
            {
                case 1: return b * s;
                case 2: return b + s - b * s;
                case 3: return BlendChannel(s, b, 8);
                case 4: return Mathf.Min(b, s);
                case 5: return Mathf.Max(b, s);
                case 6: return b == 0f ? 0f : s >= 1f ? 1f : Mathf.Min(1f, b / (1f - s));
                case 7: return b >= 1f ? 1f : s == 0f ? 0f : 1f - Mathf.Min(1f, (1f - b) / s);
                case 8: return s <= .5f ? 2f * b * s : 1f - 2f * (1f - b) * (1f - s);
                case 9:
                    float curve = b <= .25f ? ((16f * b - 12f) * b + 4f) * b : Mathf.Sqrt(b);
                    return s <= .5f ? b - (1f - 2f * s) * b * (1f - b) : b + (2f * s - 1f) * (curve - b);
                case 10: return Mathf.Abs(b - s);
                case 11: return b + s - 2f * b * s;
                case 16: return Mathf.Min(1f, b + s);
                case 17: return Mathf.Max(0f, b - s);
                case 18: return b == 0f ? 0f : s == 0f ? 1f : Mathf.Min(1f, b / s);
                default: throw new InvalidDataException($"Unsupported blend mode {mode}.");
            }
        }

        private static Vector3 BlendHsl(Vector3 bottom, Vector3 top, int mode)
        {
            switch (mode)
            {
                case 12: return SetLuminosity(SetSaturation(top, Saturation(bottom)), Luminosity(bottom));
                case 13: return SetLuminosity(SetSaturation(bottom, Saturation(top)), Luminosity(bottom));
                case 14: return SetLuminosity(top, Luminosity(bottom));
                default: return SetLuminosity(bottom, Luminosity(top));
            }
        }

        private static float Luminosity(Vector3 c) => .3f * c.x + .59f * c.y + .11f * c.z;
        private static float Minimum(Vector3 c) => Mathf.Min(c.x, Mathf.Min(c.y, c.z));
        private static float Maximum(Vector3 c) => Mathf.Max(c.x, Mathf.Max(c.y, c.z));
        private static float Saturation(Vector3 c) => Maximum(c) - Minimum(c);
        private static Vector3 SetSaturation(Vector3 c, float saturation)
        {
            float original = Saturation(c);
            return original == 0f ? Vector3.zero : (c - Vector3.one * Minimum(c)) * (saturation / original);
        }

        private static Vector3 SetLuminosity(Vector3 c, float luminosity)
        {
            c += Vector3.one * (luminosity - Luminosity(c));
            var gray = Vector3.one * luminosity;
            float min = Minimum(c), max = Maximum(c);
            if (min < 0f) c = gray + (c - gray) * (luminosity / (luminosity - min));
            if (max > 1f) c = gray + (c - gray) * ((1f - luminosity) / (max - luminosity));
            return c;
        }
    }
}
