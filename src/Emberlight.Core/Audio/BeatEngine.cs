using System.Threading.Channels;

namespace Emberlight.Core;

/// <summary>
/// Glue for the beat-synced slideshow: an <see cref="ISystemAudioSource"/> captures, a worker thread feeds the pure
/// <see cref="BeatAnalyzer"/> (so the capture callback never does FFT work), and <see cref="AdvanceDue"/> is
/// raised on that worker thread - the slideshow hops to its UI thread itself.
/// </summary>
public sealed class BeatEngine : IDisposable
{
    private readonly ISystemAudioSource _source;
    private readonly BeatAnalyzer _analyzer;
    private readonly Channel<float[]> _blocks = Channel.CreateUnbounded<float[]>(new UnboundedChannelOptions { SingleReader = true });

    public event Action? AdvanceDue;

    private BeatEngine(ISystemAudioSource source, BeatOptions options)
    {
        _source = source;
        _analyzer = new BeatAnalyzer(source.SampleRate, options);
        _analyzer.AdvanceDue += _ => AdvanceDue?.Invoke();
        _source.SamplesAvailable += block => _blocks.Writer.TryWrite(block);
        _ = Task.Run(async () =>
        {
            await foreach (var block in _blocks.Reader.ReadAllAsync()) _analyzer.Process(block);
        });
    }

    /// <summary>Starts listening, or returns null with a readable reason (shown to the user as a message).</summary>
    public static BeatEngine? TryStart(Func<ISystemAudioSource> createSource, BeatOptions options, out string? error)
    {
        ISystemAudioSource? source = null;
        try
        {
            source = createSource();
            source.Start();
            error = null;
            return new BeatEngine(source, options);
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException)
        {
            source?.Dispose();
            error = ex.Message;
            return null;
        }
    }

    public BeatSnapshot Snapshot() => _analyzer.Snapshot();

    public BeatDiagnostics Diagnostics() => _analyzer.Diagnostics();

    public void Dispose()
    {
        _source.Dispose();
        _blocks.Writer.TryComplete();
    }
}
