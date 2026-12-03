using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using NLayer;
using NVorbis;
using ScavLib.assets;
using ScavLib.bootstrap;

namespace ScavLib.audio
{
    /// <summary>Enables synchronous MPEG audio and Ogg Vorbis imports.</summary>
    public sealed class AudioModule : IScavLibModule
    {
        public string Name => "Audio";
        public int Order => 0;

        public void Init(ScavLibModuleContext ctx)
        {
            AppDomain.CurrentDomain.AssemblyResolve += ResolveCodec;
            try { ctx.RegisterCompressedAudio(OpenMpeg, OpenVorbis); }
            catch
            {
                AppDomain.CurrentDomain.AssemblyResolve -= ResolveCodec;
                throw;
            }
        }

        private static readonly Assembly Module = typeof(AudioModule).Assembly;
        private static readonly Dictionary<string, Assembly> Codecs = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

        private static Assembly ResolveCodec(object sender, ResolveEventArgs args)
        {
            if (!ReferenceEquals(args.RequestingAssembly, Module)) return null;
            string name = new AssemblyName(args.Name).Name;
            lock (Codecs)
            {
                if (Codecs.TryGetValue(name, out var loaded)) return loaded;
                using (var resource = Module.GetManifestResourceStream("ScavLib.Audio.Codecs." + name + ".dll.deflate"))
                {
                    if (resource == null) return null;
                    using (var compressed = new DeflateStream(resource, CompressionMode.Decompress))
                    using (var buffer = new MemoryStream())
                    {
                        compressed.CopyTo(buffer);
                        loaded = Assembly.Load(buffer.ToArray());
                        Codecs.Add(name, loaded);
                        return loaded;
                    }
                }
            }
        }

        // Module discovery enumerates types before Init has installed the resolver.
        private static ICompressedAudioReader OpenMpeg(Stream input)
        {
            var reader = new MpegFile(input);
            return new PcmReader(reader, reader.Channels, reader.SampleRate, reader.ReadSamples);
        }

        private static ICompressedAudioReader OpenVorbis(Stream input)
        {
            var reader = new VorbisReader(input, closeOnDispose: false);
            return new PcmReader(reader, reader.Channels, reader.SampleRate, reader.ReadSamples);
        }

        private sealed class PcmReader : ICompressedAudioReader
        {
            private readonly IDisposable _reader;
            private readonly Func<float[], int, int, int> _read;
            public int Channels { get; }
            public int SampleRate { get; }

            internal PcmReader(IDisposable reader, int channels, int sampleRate, Func<float[], int, int, int> read)
            {
                _reader = reader;
                _read = read;
                Channels = channels;
                SampleRate = sampleRate;
            }

            public int ReadSamples(float[] buffer, int offset, int count) => _read(buffer, offset, count);
            public void Dispose() => _reader.Dispose();
        }
    }
}
