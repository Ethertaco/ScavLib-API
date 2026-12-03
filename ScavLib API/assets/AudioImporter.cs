using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ScavLib.assets
{
    internal enum AudioEncoding { Wave, Aiff, Mpeg, Vorbis }

    internal static class AudioImporter
    {
        internal const long MaxSourceBytes = 256L * 1024 * 1024;
        private const int MaxPcmValues = 32 * 1024 * 1024;
        private static Func<Stream, ICompressedAudioReader> _openMpeg;
        private static Func<Stream, ICompressedAudioReader> _openVorbis;

        internal static void RegisterCompressedAudio(Func<Stream, ICompressedAudioReader> openMpeg,
            Func<Stream, ICompressedAudioReader> openVorbis)
        {
            if (openMpeg == null) throw new ArgumentNullException(nameof(openMpeg));
            if (openVorbis == null) throw new ArgumentNullException(nameof(openVorbis));
            if (_openMpeg != null) throw new InvalidOperationException("Compressed audio readers are already registered.");
            _openMpeg = openMpeg;
            _openVorbis = openVorbis;
        }

        internal static AudioEncoding GetEncoding(AssetBytes source)
        {
            switch (Path.GetExtension(source.Name).ToLowerInvariant())
            {
                case ".wav":
                case ".cue": return AudioEncoding.Wave;
                case ".aif":
                case ".aiff": return AudioEncoding.Aiff;
                case ".mp1":
                case ".mp2":
                case ".mp3": return AudioEncoding.Mpeg;
                case ".ogg": return AudioEncoding.Vorbis;
                default: throw new AssetIssue("UnsupportedAudioFormat", source.Field,
                    $"'{source.Name}' needs a .wav, .cue, .aif, .aiff, .mp1, .mp2, .mp3 or .ogg extension.");
            }
        }

        internal static AudioClip Load(AssetBytes source, AudioEncoding encoding, Stream input)
        {
            (float[] Samples, int Channels, int Rate) audio;
            try
            {
                switch (encoding)
                {
                    case AudioEncoding.Wave: audio = WaveAudio.Read(source, input); break;
                    case AudioEncoding.Aiff: audio = AiffAudio.Read(source, input); break;
                    case AudioEncoding.Mpeg: audio = ReadCompressed(source, input, _openMpeg); break;
                    default: audio = ReadCompressed(source, input, _openVorbis); break;
                }
            }
            catch (AssetIssue) { throw; }
            catch (Exception error) when (error is InvalidDataException || error is IOException ||
                error is ArgumentException || error is IndexOutOfRangeException || error is OverflowException ||
                error is InvalidOperationException || error is NotSupportedException)
            {
                throw BadAudio(source, error.Message);
            }

            for (int i = 0; i < audio.Samples.Length; i++)
            {
                float value = audio.Samples[i];
                if (!AssetCache.Finite(value)) throw BadAudio(source, "Audio contains a non-finite sample.");
                audio.Samples[i] = Mathf.Clamp(value, -1f, 1f);
            }

            AudioClip clip = null;
            try
            {
                clip = AudioClip.Create(Path.GetFileNameWithoutExtension(source.Name), audio.Samples.Length / audio.Channels,
                    audio.Channels, audio.Rate, stream: false);
                if (!clip || !clip.SetData(audio.Samples, 0)) throw BadAudio(source, "Unity could not create a clip from the decoded PCM.");
                return clip;
            }
            catch (Exception error)
            {
                if (clip) UnityEngine.Object.Destroy(clip);
                if (error is UnityException || error is ArgumentException) throw BadAudio(source, error.Message);
                throw;
            }
        }

        private static (float[], int, int) ReadCompressed(AssetBytes source, Stream input,
            Func<Stream, ICompressedAudioReader> open)
        {
            if (open == null)
                throw new AssetIssue("MissingAudioModule", source.Field,
                    $"'{source.Name}' requires ScavLib API.Audio.dll alongside ScavLib API.dll.");
            using (var reader = open(input))
            {
                int channels = reader.Channels;
                int rate = reader.SampleRate;
                return (ReadPcm(source, channels, rate, reader.ReadSamples), channels, rate);
            }
        }

        private static float[] ReadPcm(AssetBytes source, int channels, int rate, Func<float[], int, int, int> read)
        {
            SampleCount(source, 1, channels, rate);
            var samples = new List<float>();
            var block = new float[4096 * channels];
            int count;
            while ((count = read(block, 0, block.Length)) > 0)
            {
                if (count > block.Length || count % channels != 0)
                    throw BadAudio(source, "The decoder returned incomplete sample frames.");
                if (count > MaxPcmValues - samples.Count) throw TooManySamples(source);
                for (int i = 0; i < count; i++) samples.Add(block[i]);
            }
            SampleCount(source, samples.Count / channels, channels, rate);
            return samples.ToArray();
        }

        internal static int SampleCount(AssetBytes source, long frames, int channels, int rate)
        {
            if (channels < 1 || channels > 8 || rate < 1 || frames < 1)
                throw BadAudio(source, "Expected a sample rate, at least one frame, and one to eight channels.");
            if (frames > MaxPcmValues / channels) throw TooManySamples(source);
            return (int)frames * channels;
        }

        private static AssetIssue TooManySamples(AssetBytes source) =>
            new AssetIssue("AudioTooLarge", source.Field, $"'{source.Name}' exceeds the 128 MiB decoded PCM limit.");

        private static AssetIssue BadAudio(AssetBytes source, string reason) =>
            new AssetIssue("InvalidAudio", source.Field, $"Could not decode '{source.Name}': {reason}");
    }
}
