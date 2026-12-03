using System;

namespace ScavLib.assets
{
    /// <summary>A decoder stream that supplies interleaved PCM samples to the core asset importer.</summary>
    public interface ICompressedAudioReader : IDisposable
    {
        int Channels { get; }
        int SampleRate { get; }

        /// <summary>Reads up to count samples. Return zero at the end of the stream.</summary>
        int ReadSamples(float[] buffer, int offset, int count);
    }
}
