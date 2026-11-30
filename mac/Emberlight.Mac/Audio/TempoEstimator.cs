namespace Emberlight.Mac;

/// <summary>Tempo and how sure we are of it. <see cref="Bpm"/> is octave-folded into [90, 180): a 60 BPM pulse
/// reports 120, a 200 BPM one reports 100 (an onset list can't tell a tempo from its double or half).</summary>
internal readonly record struct TempoEstimate(double Bpm, double Confidence);

/// <summary>
/// Turns onset times into a tempo over a running window (10-20 s: the long window is the smoothing). Every pair of
/// onsets up to three beats apart votes for the tempo its interval implies, folded into one octave and spread over
/// neighbouring BPM values; the tallest peak wins. Missing or extra onsets only add a little noise to other bins.
/// </summary>
internal sealed class TempoEstimator
{
    public const double MinBpm = 90, MaxBpm = 180;
    private const int MinOnsets = 6;
    private const double MaxInterval = 4.0;
    private const double Spread = 2.5;              // a vote reaches this many BPM either side, fading out linearly

    private readonly List<double> _onsets = new();
    private readonly double _windowSeconds;

    public TempoEstimator(double windowSeconds) => _windowSeconds = windowSeconds;

    public int Count => _onsets.Count;

    public void Add(double time)
    {
        _onsets.Add(time);
        while (_onsets.Count > 0 && time - _onsets[0] > _windowSeconds) _onsets.RemoveAt(0);
    }

    public TempoEstimate? Estimate()
    {
        if (_onsets.Count < MinOnsets) return null;

        int bins = (int)(MaxBpm - MinBpm);
        var hist = new double[bins];
        for (int i = 0; i < _onsets.Count; i++)
        {
            for (int k = 1; k <= 3 && i + k < _onsets.Count; k++)
            {
                double d = _onsets[i + k] - _onsets[i];
                if (d <= 0 || d > MaxInterval) continue;
                double bpm = 60 / d;
                while (bpm < MinBpm) bpm *= 2;
                while (bpm >= MaxBpm) bpm /= 2;
                int lo = Math.Max(0, (int)Math.Floor(bpm - MinBpm - Spread)), hi = Math.Min(bins - 1, (int)Math.Ceiling(bpm - MinBpm + Spread));
                for (int b = lo; b <= hi; b++)
                {
                    double w = 1 - Math.Abs(MinBpm + b - bpm) / Spread;
                    if (w > 0) hist[b] += w;
                }
            }
        }

        int peak = 0;
        double total = 0;
        for (int b = 0; b < bins; b++) { total += hist[b]; if (hist[b] > hist[peak]) peak = b; }
        if (total <= 0) return null;

        double mass = 0, weighted = 0;
        for (int b = Math.Max(0, peak - 3); b <= Math.Min(bins - 1, peak + 3); b++)
        {
            mass += hist[b];
            weighted += hist[b] * (MinBpm + b);
        }
        return new TempoEstimate(weighted / mass, mass / total);
    }
}
