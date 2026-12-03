using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using UnityEngine;

namespace ScavLib.assets
{
    // The container uses little-endian frame/chunk sizes and zlib-wrapped cel pixels.
    internal sealed partial class AsepriteDocument
    {
        private const int MemoryLimit = 128 * 1024 * 1024;
        private readonly List<Layer> _layers = new List<Layer>();
        private readonly List<Frame> _frames = new List<Frame>();
        private readonly List<Tileset> _tilesets = new List<Tileset>();
        private readonly Dictionary<string, Tag> _tags = new Dictionary<string, Tag>(StringComparer.Ordinal);
        private readonly int _bytesPerPixel, _flags, _transparentIndex;
        private readonly int _fallbackDuration;
        private long _decodedBytes;

        internal int Width { get; }
        internal int Height { get; }
        internal int Count => _frames.Count;
        internal int DurationMs(int index) => _frames[index].Milliseconds;

        private AsepriteDocument(BinaryReader reader)
        {
            if (reader.BaseStream.Length < 128 || reader.ReadUInt32() != reader.BaseStream.Length || reader.ReadUInt16() != 0xa5e0)
                throw new InvalidDataException("Invalid Aseprite file header.");
            int frameCount = reader.ReadUInt16();
            Width = reader.ReadUInt16();
            Height = reader.ReadUInt16();
            int bits = reader.ReadUInt16();
            if (frameCount == 0 || Width == 0 || Height == 0 || (bits != 8 && bits != 16 && bits != 32))
                throw new InvalidDataException("Expected frames in indexed, grayscale or RGBA format.");
            if ((long)Width * Height * 4 * frameCount > MemoryLimit)
                throw new InvalidDataException("The full animation exceeds 128 MiB of canvas pixels.");
            _bytesPerPixel = bits / 8;
            _flags = reader.ReadInt32();
            _fallbackDuration = reader.ReadUInt16();
            reader.BaseStream.Position = 28;
            _transparentIndex = reader.ReadByte();
            reader.BaseStream.Position = 128;
            var palette = new Color32[256];

            for (int i = 0; i < frameCount; i++) ReadFrame(reader, ref palette);
            if (reader.BaseStream.Position != reader.BaseStream.Length)
                throw new InvalidDataException("Unexpected data after the declared frames.");
        }

        internal static AsepriteDocument Read(Stream stream)
        {
            if (stream.Length > MemoryLimit) throw new InvalidDataException("Aseprite files must be at most 128 MiB.");
            using (var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true))
                return new AsepriteDocument(reader);
        }

        private void ReadFrame(BinaryReader reader, ref Color32[] palette)
        {
            long start = reader.BaseStream.Position;
            uint size = reader.ReadUInt32();
            long end = start + size;
            if (size < 16 || end > reader.BaseStream.Length || reader.ReadUInt16() != 0xf1fa)
                throw new InvalidDataException("Invalid Aseprite frame header or size.");
            uint chunks = reader.ReadUInt16();
            int millis = reader.ReadUInt16();
            reader.ReadUInt16();
            uint extended = reader.ReadUInt32();
            if (extended != 0) chunks = extended;
            if (chunks > (size - 16) / 6) throw new InvalidDataException("Invalid frame chunk count.");
            var frame = new Frame { Milliseconds = millis != 0 ? millis : Math.Max(1, _fallbackDuration) };
            var legacy = palette;
            var modern = palette;
            for (uint i = 0; i < chunks; i++)
            {
                if (end - reader.BaseStream.Position < 6) throw new InvalidDataException("Truncated chunk header.");
                uint chunkSize = reader.ReadUInt32();
                int type = reader.ReadUInt16();
                if (chunkSize < 6 || chunkSize - 6 > end - reader.BaseStream.Position)
                    throw new InvalidDataException("A chunk exceeds its frame.");
                int length = (int)chunkSize - 6;
                switch (type)
                {
                    case 0x2004:
                    case 0x2005:
                    case 0x2018:
                    case 0x2019:
                    case 0x2023:
                    case 0x0004:
                    case 0x0011:
                        using (var chunk = new BinaryReader(new MemoryStream(reader.ReadBytes(length), writable: false)))
                        {
                            switch (type)
                            {
                                case 0x2004: ReadLayer(chunk); break;
                                case 0x2005: ReadCel(chunk, frame); break;
                                case 0x2018: ReadTags(chunk); break;
                                case 0x2019: modern = ReadPalette(chunk, modern); break;
                                case 0x2023: ReadTileset(chunk); break;
                                default: legacy = ReadLegacyPalette(chunk, legacy, type == 0x0011); break;
                            }
                        }
                        break;
                    default: reader.BaseStream.Position += length; break;
                }
            }
            if (reader.BaseStream.Position != end) throw new InvalidDataException("Frame size does not match its chunks.");
            palette = ReferenceEquals(modern, palette) ? legacy : modern;
            frame.Palette = palette;
            _frames.Add(frame);
        }

        private void ReadLayer(BinaryReader reader)
        {
            var layer = new Layer { Index = _layers.Count, Flags = reader.ReadUInt16(), Kind = reader.ReadUInt16(), Level = reader.ReadUInt16() };
            reader.ReadUInt32();
            layer.Blend = reader.ReadUInt16();
            layer.Opacity = reader.ReadByte() / 255f;
            reader.ReadBytes(3);
            layer.Name = ReadString(reader);
            if (layer.Kind == 2) layer.Tileset = reader.ReadUInt32();
            if (layer.Level > 64) throw new InvalidDataException("Layer nesting exceeds 64 levels.");
            _layers.Add(layer);
        }

        private void ReadCel(BinaryReader reader, Frame frame)
        {
            int layer = reader.ReadUInt16();
            var cel = new Cel { X = reader.ReadInt16(), Y = reader.ReadInt16(), Alpha = reader.ReadByte() / 255f };
            cel.Kind = reader.ReadUInt16();
            cel.Z = reader.ReadInt16();
            reader.ReadBytes(5);
            if (cel.Kind == 1) cel.Link = reader.ReadUInt16();
            else if (cel.Kind == 0 || cel.Kind == 2)
            {
                cel.Width = reader.ReadUInt16();
                cel.Height = reader.ReadUInt16();
                long size = (long)cel.Width * cel.Height * _bytesPerPixel;
                if (size <= 0 || (_decodedBytes += size) > MemoryLimit)
                    throw new InvalidDataException("Invalid cel dimensions or 128 MiB cel limit exceeded.");
                cel.Data = cel.Kind == 0 ? reader.ReadBytes((int)size) : Inflate(reader, (int)size);
                if (cel.Data.Length != size) throw new InvalidDataException("Truncated raw cel pixels.");
            }
            else if (cel.Kind == 3)
            {
                cel.Width = reader.ReadUInt16();
                cel.Height = reader.ReadUInt16();
                if (reader.ReadUInt16() != 32) throw new InvalidDataException("Expected 32-bit tilemap cells.");
                cel.IdMask = reader.ReadUInt32();
                cel.FlipX = reader.ReadUInt32();
                cel.FlipY = reader.ReadUInt32();
                cel.FlipDiagonal = reader.ReadUInt32();
                reader.ReadBytes(10);
                cel.Data = Inflate(reader, Reserve((long)cel.Width * cel.Height * 4));
            }
            if (frame.Cels.ContainsKey(layer)) throw new InvalidDataException("A frame contains two cels for one layer.");
            frame.Cels.Add(layer, cel);
        }

        private void ReadTileset(BinaryReader reader)
        {
            reader.ReadUInt32();
            uint flags = reader.ReadUInt32();
            var tiles = new Tileset { Count = reader.ReadUInt32(), Width = reader.ReadUInt16(), Height = reader.ReadUInt16(),
                ZeroIsEmpty = (flags & 4) != 0 };
            reader.ReadBytes(16);
            ReadString(reader);
            if ((flags & 1) != 0) reader.ReadUInt64();
            if ((flags & 2) != 0)
            {
                uint compressed = reader.ReadUInt32();
                if (compressed != reader.BaseStream.Length - reader.BaseStream.Position)
                    throw new InvalidDataException("Invalid embedded tileset length.");
                tiles.Pixels = Inflate(reader, Reserve((long)tiles.Width * tiles.Height * tiles.Count * _bytesPerPixel));
            }
            _tilesets.Add(tiles);
        }

        private int Reserve(long size)
        {
            if (size <= 0 || size > MemoryLimit || (_decodedBytes += size) > MemoryLimit)
                throw new InvalidDataException("Invalid image dimensions or 128 MiB cel limit exceeded.");
            return (int)size;
        }

        private void ReadTags(BinaryReader reader)
        {
            int count = reader.ReadUInt16();
            reader.ReadBytes(8);
            for (int i = 0; i < count; i++)
            {
                var tag = new Tag { Start = reader.ReadUInt16(), End = reader.ReadUInt16(), Direction = reader.ReadByte(), Repeat = reader.ReadUInt16() };
                reader.ReadBytes(10);
                string name = ReadString(reader);
                if (_tags.ContainsKey(name)) throw new InvalidDataException($"Duplicate animation tag '{name}'.");
                _tags.Add(name, tag);
            }
        }

        internal int[] Order(string tagName, out bool loop)
        {
            loop = true;
            if (tagName == null) return Enumerable.Range(0, Count).ToArray();
            if (!_tags.TryGetValue(tagName, out var tag) || tag.Start > tag.End || tag.End >= Count || tag.Direction > 3)
                throw new AssetIssue("InvalidAsepriteTag", "tag", $"Tag '{tagName}' is missing or has an invalid range or direction.");
            var span = Enumerable.Range(tag.Start, tag.End - tag.Start + 1).ToArray();
            if (tag.Direction == 1 || tag.Direction == 3) Array.Reverse(span);
            loop = tag.Repeat == 0;
            if (span.Length == 1 && loop) return span;
            bool pingPong = tag.Direction >= 2;
            if (!pingPong && loop) return span;
            if (pingPong && loop)
                return span.Concat(span.Reverse().Skip(1).Take(Math.Max(0, span.Length - 2))).ToArray();
            if ((long)tag.Repeat * span.Length > 262144)
                throw new AssetIssue("InvalidAsepriteTag", "tag", $"The finite repeat count of '{tagName}' expands past 262,144 frames.");
            var order = new List<int>();
            for (int i = 0; i < tag.Repeat; i++)
            {
                order.AddRange(i != 0 && pingPong && span.Length > 1 ? span.Skip(1) : span);
                if (pingPong) Array.Reverse(span);
            }
            return order.ToArray();
        }

        private static string ReadString(BinaryReader reader)
        {
            int count = reader.ReadUInt16();
            byte[] bytes = reader.ReadBytes(count);
            if (bytes.Length != count) throw new EndOfStreamException();
            return Encoding.UTF8.GetString(bytes);
        }

        private static Color32[] ReadPalette(BinaryReader reader, Color32[] previous)
        {
            uint total = reader.ReadUInt32();
            uint first = reader.ReadUInt32();
            uint last = reader.ReadUInt32();
            if (first > last || last >= total || total > 65536)
                throw new InvalidDataException("Invalid palette range.");
            reader.ReadUInt64();
            var palette = (Color32[])previous.Clone();
            for (uint i = first; i <= last; i++)
            {
                ushort flags = reader.ReadUInt16();
                var color = new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte());
                if ((flags & 1) != 0) ReadString(reader);
                if (i < palette.Length) palette[i] = color;
            }
            return palette;
        }

        private static Color32[] ReadLegacyPalette(BinaryReader reader, Color32[] previous, bool sixBit)
        {
            int packets = reader.ReadUInt16();
            int index = 0;
            var palette = (Color32[])previous.Clone();
            for (int i = 0; i < packets; i++)
            {
                index += reader.ReadByte();
                int count = reader.ReadByte();
                if (count == 0) count = 256;
                if (index + count > 256) throw new InvalidDataException("Invalid legacy palette size.");
                for (int n = 0; n < count; n++)
                {
                    int r = reader.ReadByte(), g = reader.ReadByte(), b = reader.ReadByte();
                    if (sixBit)
                    {
                        if ((r | g | b) > 63) throw new InvalidDataException("Invalid six-bit palette channel.");
                        r = r * 255 / 63; g = g * 255 / 63; b = b * 255 / 63;
                    }
                    palette[index++] = new Color32((byte)r, (byte)g, (byte)b, 255);
                }
            }
            return palette;
        }

        private static byte[] Inflate(BinaryReader reader, int length)
        {
            byte[] data = reader.ReadBytes((int)(reader.BaseStream.Length - reader.BaseStream.Position));
            if (data.Length < 6 || (data[0] & 15) != 8 || (data[0] >> 4) > 7 ||
                ((data[0] << 8) | data[1]) % 31 != 0 || (data[1] & 32) != 0)
                throw new InvalidDataException("Invalid zlib cel header.");
            var pixels = new byte[length];
            using (var compressed = new MemoryStream(data, 2, data.Length - 6, writable: false))
            using (var deflate = new DeflateStream(compressed, CompressionMode.Decompress))
            {
                int offset = 0;
                while (offset < length)
                {
                    int read = deflate.Read(pixels, offset, length - offset);
                    if (read == 0) throw new InvalidDataException("Truncated compressed cel pixels.");
                    offset += read;
                }
                if (deflate.ReadByte() != -1) throw new InvalidDataException("Cel expands beyond its declared dimensions.");
            }
            uint a = 1, b = 0;
            foreach (byte pixel in pixels) { a = (a + pixel) % 65521; b = (b + a) % 65521; }
            int trailer = data.Length - 4;
            uint checksum = ((uint)data[trailer] << 24) | ((uint)data[trailer + 1] << 16) |
                ((uint)data[trailer + 2] << 8) | data[trailer + 3];
            if (((b << 16) | a) != checksum) throw new InvalidDataException("Cel pixel checksum mismatch.");
            return pixels;
        }

        private sealed class Layer { internal int Index, Flags, Kind, Level, Blend; internal uint Tileset; internal float Opacity; internal string Name; }
        private sealed class Frame
        {
            internal int Milliseconds;
            internal Color32[] Palette;
            internal readonly Dictionary<int, Cel> Cels = new Dictionary<int, Cel>();
        }
        private sealed class Cel
        {
            internal int X, Y, Z, Kind, Link, Width, Height;
            internal float Alpha;
            internal uint IdMask, FlipX, FlipY, FlipDiagonal;
            internal byte[] Data;
        }
        private sealed class Tileset { internal uint Count; internal int Width, Height; internal bool ZeroIsEmpty; internal byte[] Pixels; }
        private sealed class Tag { internal int Start, End, Direction, Repeat; }
    }
}
