namespace Emberlight.Core;

/// <summary>
/// Everything the computer is playing, as mono floating-point samples, for beat detection. The Windows
/// implementation (WASAPI loopback) lives in the App; the beat tracker only sees this interface.
/// </summary>
public interface ISystemAudioSource : IDisposable
{
    /// <summary>Samples per second of the blocks <see cref="SamplesAvailable"/> delivers. Valid after
    /// <see cref="Start"/> and constant until disposal, even if the output device changes underneath.</summary>
    int SampleRate { get; }

    /// <summary>Raised on a capture thread with a freshly allocated mono block (values around -1..1); keep the
    /// handler quick. Blocks are contiguous in time: stretches where nothing plays arrive as zeros, so the stream
    /// never stalls.</summary>
    event Action<float[]>? SamplesAvailable;

    /// <summary>Starts listening. Throws <see cref="InvalidOperationException"/> with a message fit for the user
    /// if capture isn't possible (no output device, unsupported format, ...).</summary>
    void Start();
}
