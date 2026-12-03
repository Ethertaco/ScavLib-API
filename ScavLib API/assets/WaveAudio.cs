using System;
using System.IO;
using System.Text;

namespace ScavLib.assets
{
    /// <summary>Reads little-endian RIFF PCM or IEEE floating-point samples.</summary>
    internal static class WaveAudio
    {
        private const uint Riff = 0x46464952;
        private const uint Wave = 0x45564157;
        private const uint Format = 0x20746d66;
        private const uint Data = 0x61746164;
        private static readonly Guid PcmSubformat = new Guid("00000001-0000-0010-8000-00aa00389b71");
        private static readonly Guid FloatSubformat = new Guid("00000003-0000-0010-8000-00aa00389b71");

        internal static (float[] Samples, int Channels, int Rate) Read(AssetBytes source, Stream stream)
        {
            using (var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true))
            {
                if (reader.ReadUInt32() != Riff) throw Invalid("Expected a RIFF header.");
                long end = 8L + reader.ReadUInt32();
                if (reader.ReadUInt32() != Wave || end < stream.Position || end > stream.Length)
                    throw Invalid("Invalid or truncated WAVE container.");

                WaveFormat? format = null;
                long dataStart = 0;
                uint dataSize = 0;
                while (stream.Position < end)
                {
                    if (end - stream.Position < 8) throw Invalid("Truncated WAVE chunk header.");
                    uint type = reader.ReadUInt32();
                    uint size = reader.ReadUInt32();
                    long next = stream.Position + size + (size & 1);
                    if (next > end) throw Invalid("A WAVE chunk extends past the end of the container.");
                    if (type == Format && !format.HasValue) format = ReadFormat(reader, size);
                    else if (type == Data && dataStart == 0)
                    {
                        dataStart = stream.Position;
                        dataSize = size;
                    }
                    stream.Position = next;
                }

                if (!format.HasValue || dataStart == 0) throw Invalid("Missing WAVE format or sample data.");
                var fw = format.Value;
                if (dataSize % fw.BlockAlign != 0) throw Invalid("The WAVE data ends in a partial sample frame.");
                int count = AudioImporter.SampleCount(source, dataSize / fw.BlockAlign, fw.Channels, fw.Rate);
                var samples = new float[count];
                stream.Position = dataStart;
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = fw.Floating ? (fw.Bits == 32 ? reader.ReadSingle() : (float)reader.ReadDouble()) : ReadPcm(reader, fw.Bits);
                return (samples, fw.Channels, fw.Rate);
            }
        }

        private static WaveFormat ReadFormat(BinaryReader reader, uint size)
        {
            if (size < 16) throw Invalid("Truncated WAVE format.");
            ushort encoding = reader.ReadUInt16();
            int channels = reader.ReadUInt16();
            uint rate = reader.ReadUInt32();
            reader.ReadUInt32(); // Average bytes per second.
            ushort blockAlign = reader.ReadUInt16();
            int bits = reader.ReadUInt16();
            if (encoding == 0xfffe)
            {
                if (size < 40) throw Invalid("Truncated extensible WAVE format.");
                ushort extraSize = reader.ReadUInt16();
                int validBits = reader.ReadUInt16();
                if (extraSize < 22 || extraSize > size - 18 || validBits == 0 || validBits > bits)
                    throw Invalid("Invalid extensible WAVE sample precision.");
                reader.ReadUInt32(); // Speaker mask.
                var subformat = new Guid(reader.ReadBytes(16));
                encoding = (ushort)(subformat == PcmSubformat ? 1 : subformat == FloatSubformat ? 3 : 0);
            }
            bool floating = encoding == 3;
            bool supported = floating ? bits == 32 || bits == 64 : encoding == 1 && (bits == 8 || bits == 16 || bits == 24 || bits == 32);
            if (!supported) throw Invalid($"Unsupported WAVE encoding {encoding}, {bits} bits per sample. Use PCM or IEEE floating point.");
            if (blockAlign == 0 || blockAlign != channels * (bits / 8) || rate > int.MaxValue)
                throw Invalid("Inconsistent WAVE channel, sample rate or frame size.");
            return new WaveFormat(channels, (int)rate, bits, blockAlign, floating);
        }

        private static float ReadPcm(BinaryReader reader, int bits)
        {
            switch (bits)
            {
                case 8: return (reader.ReadByte() - 128) / 128f;
                case 16: return reader.ReadInt16() / 32768f;
                case 24:
                    int value = reader.ReadByte() | reader.ReadByte() << 8 | reader.ReadSByte() << 16;
                    return value / 8388608f;
                default: return (float)(reader.ReadInt32() / 2147483648d);
            }
        }

        private static InvalidDataException Invalid(string message) => new InvalidDataException(message);

        private readonly struct WaveFormat
        {
            internal readonly int Channels, Rate, Bits;
            internal readonly ushort BlockAlign;
            internal readonly bool Floating;

            internal WaveFormat(int channels, int rate, int bits, ushort blockAlign, bool floating)
            {
                Channels = channels;
                Rate = rate;
                Bits = bits;
                BlockAlign = blockAlign;
                Floating = floating;
            }
        }
    }
}
