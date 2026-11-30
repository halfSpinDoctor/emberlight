using System.Threading.Channels;

namespace Emberlight.Mac;

/// <summary>
/// Glue for the beat-synced slideshow: <see cref="SystemAudioTap"/> captures, a worker thread feeds the pure
/// <see cref="BeatAnalyzer"/> (so the audio callback never does FFT work), and <see cref="AdvanceDue"/> fires on
/// that worker thread - the slideshow hops to the main thread itself.
/// </summary>
internal sealed class BeatEngine : IDisposable
{
    private readonly SystemAudioTap _tap;
    private readonly BeatAnalyzer _analyzer;
    private readonly Channel<float[]> _blocks = Channel.CreateUnbounded<float[]>(new UnboundedChannelOptions { SingleReader = true });

    public event Action? AdvanceDue;

    private BeatEngine(SystemAudioTap tap, BeatOptions options)
    {
        _tap = tap;
        _analyzer = new BeatAnalyzer(tap.SampleRate, options);
        _analyzer.AdvanceDue += _ => AdvanceDue?.Invoke();
        _tap.SamplesAvailable += block => _blocks.Writer.TryWrite(block);
        _ = Task.Run(async () =>
        {
            await foreach (var block in _blocks.Reader.ReadAllAsync()) _analyzer.Process(block);
        });
    }

    /// <summary>Starts listening, or returns null with a readable reason (shown to the user as a toast).</summary>
    public static BeatEngine? TryStart(BeatOptions options, out string? error)
    {
        var tap = new SystemAudioTap();
        try
        {
            tap.Start();
            error = null;
            return new BeatEngine(tap, options);
        }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            tap.Dispose();
            error = ex.Message;
            return null;
        }
    }

    public BeatSnapshot Snapshot() => _analyzer.Snapshot();

    public BeatDiagnostics Diagnostics() => _analyzer.Diagnostics();

    public void Dispose()
    {
        _tap.Dispose();
        _blocks.Writer.TryComplete();
    }
}
