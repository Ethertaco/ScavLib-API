using System;
using System.IO;
using System.Net;
using System.Text;

namespace ScavLib.assets
{
    /// <summary>Reads signed PCM stored in an AIFF or uncompressed AIFF-C container.</summary>
    internal static class AiffAudio
    {
        private const uint Form = 0x464f524d;
        private const uint Aiff = 0x41494646;
        private const uint Aifc = 0x41494643;
        private const uint Common = 0x434f4d4d;
        private const uint Sound = 0x53534e44;
        private const uint Uncompressed = 0x4e4f4e45;

        internal static (float[] Samples, int Channels, int Rate) Read(AssetBytes source, Stream stream)
        {
            using (var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true))
            {
                if (ReadUInt32(reader) != Form) throw new InvalidDataException("Expected an AIFF FORM header.");
                long end = 8L + ReadUInt32(reader);
                uint kind = ReadUInt32(reader);
                if ((kind != Aiff && kind != Aifc) || end < stream.Position || end > stream.Length)
                    throw new InvalidDataException("Invalid or truncated AIFF container.");

                (int Channels, uint Frames, int SampleBytes, int Rate)? format = null;
                long dataStart = 0, dataEnd = 0;
                while (stream.Position < end)
                {
                    if (end - stream.Position < 8) throw new InvalidDataException("Truncated AIFF chunk header.");
                    uint id = ReadUInt32(reader);
                    uint size = ReadUInt32(reader);
                    long payloadEnd = stream.Position + size;
                    long next = payloadEnd + (size & 1);
                    if (next > end) throw new InvalidDataException("An AIFF chunk extends past the end of the container.");
                    if (id == Common && !format.HasValue) format = ReadCommon(reader, size, compressedContainer: kind == Aifc);
                    else if (id == Sound && dataStart == 0)
                    {
                        if (size < 8) throw new InvalidDataException("Truncated AIFF sound data header.");
                        uint offset = ReadUInt32(reader);
                        reader.ReadUInt32(); // Storage block size.
                        dataStart = stream.Position + offset;
                        dataEnd = payloadEnd;
                    }
                    stream.Position = next;
                }

                if (!format.HasValue || dataStart == 0) throw new InvalidDataException("Missing AIFF common chunk or sound data.");
                var (channels, frames, sampleBytes, rate) = format.Value;
                int count = AudioImporter.SampleCount(source, frames, channels, rate);
                if ((long)count * sampleBytes > dataEnd - dataStart)
                    throw new InvalidDataException("The AIFF sound chunk is shorter than its declared frames.");

                var samples = new float[count];
                double scale = 1d / (1L << (sampleBytes * 8 - 1));
                stream.Position = dataStart;
                for (int i = 0; i < count; i++)
                {
                    int sample = reader.ReadSByte();
                    for (int b = 1; b < sampleBytes; b++) sample = (sample << 8) | reader.ReadByte();
                    samples[i] = (float)(sample * scale);
                }
                return (samples, channels, rate);
            }
        }

        private static (int, uint, int, int) ReadCommon(BinaryReader reader, uint size, bool compressedContainer)
        {
            if (size < (compressedContainer ? 22u : 18u))
                throw new InvalidDataException("Truncated AIFF common chunk.");
            int channels = IPAddress.NetworkToHostOrder(reader.ReadInt16());
            uint frames = ReadUInt32(reader);
            int bits = IPAddress.NetworkToHostOrder(reader.ReadInt16());
            int rate = ReadExtendedRate(reader);
            if (bits < 1 || bits > 32 || (compressedContainer && ReadUInt32(reader) != Uncompressed))
                throw new InvalidDataException("Expected uncompressed signed AIFF PCM with up to 32 bits per sample.");
            return (channels, frames, (bits + 7) / 8, rate);
        }

        private static int ReadExtendedRate(BinaryReader reader)
        {
            int exponent = IPAddress.NetworkToHostOrder(reader.ReadInt16());
            ulong significand = ((ulong)ReadUInt32(reader) << 32) | ReadUInt32(reader);
            double rate = significand * Math.Pow(2, exponent - 16383 - 63);
            if (exponent <= 0 || exponent == 0x7fff || (significand >> 63) == 0 ||
                rate < 1 || rate > int.MaxValue || rate != Math.Truncate(rate))
                throw new InvalidDataException("Expected a whole, positive AIFF sample rate.");
            return (int)rate;
        }

        private static uint ReadUInt32(BinaryReader reader) => unchecked((uint)IPAddress.NetworkToHostOrder(reader.ReadInt32()));
    }
}
