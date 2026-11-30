namespace Emberlight.Mac;

/// <summary>Everything the debug visualiser draws, copied out of the analyzer in one consistent snapshot.</summary>
internal sealed record BeatDiagnostics(
    // The latest FFT frame
    int SampleRate, int FrameSize, float[] Magnitudes, double[] BandEdgesHz, float[] BandLevels, float[] BandFlux,
    // The onset-strength curve (oldest first; the newest value is at NewestTime) and what the silence test compares
    double HopSeconds, float[] Envelope, double NewestTime,
    float ActivityFloor, float SilenceFraction, float WindowMax, float RecentMax, bool Silent,
    // The beat grid: beats at GridAnchor + j * GridPeriod; slides advance on those where (j - FireOffset) % GridM == 0
    bool HasGrid, double GridAnchor, double GridPeriod, long FireOffset, int GridM,
    // The tempo score curve and candidates
    double[] CurveBpm, double[] CurveScore, double[] CurveWeighted, IReadOnlyList<TempoCandidate> Candidates,
    // Where things stand
    double Bpm, double HalveAboveBpm, double Confidence, double PhaseConfidence,
    double LockConfidence, double ReleaseConfidence, bool Locked, double LeadSeconds, double LevelDb);

/// <summary>The coordinate maths behind the visualiser's graphs, kept apart from the drawing so it can be tested.</summary>
internal static class VizMath
{
    public const double MinHz = 20, MaxHz = 20000;
    public const double PastSeconds = 5.5, FutureSeconds = 0.5;

    /// <summary>Position of a frequency on the spectrum's log axis, 0 (20 Hz) to 1 (20 kHz), clamped.</summary>
    public static double FreqToFraction(double hz)
        => Math.Clamp(Math.Log(Math.Max(hz, MinHz) / MinHz) / Math.Log(MaxHz / MinHz), 0, 1);

    /// <summary>Position of a tempo on a linear axis from <paramref name="minBpm"/> to <paramref name="maxBpm"/>, clamped.</summary>
    public static double BpmToFraction(double bpm, double minBpm, double maxBpm)
        => Math.Clamp((bpm - minBpm) / (maxBpm - minBpm), 0, 1);

    /// <summary>A magnitude in dB (20 log10), floored at -100 so silence doesn't go to minus infinity.</summary>
    public static double MagnitudeDb(float magnitude) => Math.Max(-100, 20 * Math.Log10(magnitude + 1e-9));

    /// <summary>Position of a dB value between -100 (0) and 0 (1), clamped.</summary>
    public static double DbToFraction(double db) => Math.Clamp((db + 100) / 100, 0, 1);

    /// <summary>The smallest of 1, 2, 5, 10, 20, 50... that is at least <paramref name="value"/>: a steady y-axis
    /// maximum that doesn't jitter with every frame.</summary>
    public static double NiceMax(double value)
    {
        if (!(value > 0)) return 1;
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(value)));
        foreach (double step in new[] { 1.0, 2.0, 5.0, 10.0 })
            if (step * magnitude >= value) return step * magnitude;
        return 10 * magnitude;
    }

    /// <summary>The top of the tempo graph's y axis for the best score currently on it: grows at once when a score
    /// would go off the top, but shrinks only when the scores have fallen well below the current top (under 40% of
    /// it), so the axis doesn't jump back and forth while a score hovers near a step. Steps are 1-2-5 (0.05 at the
    /// smallest), with 5% headroom.</summary>
    public static double AutoScaleMax(double current, double dataMax)
    {
        double target = NiceMax(Math.Max(dataMax * 1.05, 0.05));
        if (target > current) return target;
        return dataMax * 1.05 < current * 0.4 ? target : current;
    }

    /// <summary>Position of a time on the scrolling onset graph: the newest frame sits at 1 - FutureSeconds/span, the
    /// last <see cref="PastSeconds"/> to its left, and <see cref="FutureSeconds"/> of predicted beats to its right.</summary>
    public static double TimeToFraction(double time, double newest)
        => (time - (newest - PastSeconds)) / (PastSeconds + FutureSeconds);

    /// <summary>The beats of the grid between <paramref name="from"/> and <paramref name="to"/> (seconds), each flagged
    /// when a slide advances on it.</summary>
    public static IEnumerable<(double Time, bool Advances)> GridBeats(double anchor, double period, long fireOffset, int m,
        double from, double to)
    {
        if (period <= 0 || m < 1) yield break;
        long first = (long)Math.Ceiling((from - anchor) / period), last = (long)Math.Floor((to - anchor) / period);
        for (long j = first; j <= last; j++)
            yield return (anchor + j * period, (((j - fireOffset) % m) + m) % m == 0);
    }
}
