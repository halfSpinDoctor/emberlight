namespace Emberlight.Mac;

/// <summary>
/// Turns mono audio into an "onset strength" curve, one value per hop (about 94 per second at 48 kHz): how much new
/// sound just started. The spectrum of each 1024-sample Hann-windowed frame is split into six bands (30-120, 120-300,
/// 300-800, 800-2000, 2000-5000 and 5000-12000 Hz), each band's magnitude is log-compressed, and the value is the sum
/// over bands of how much each band grew since the previous frame (spectral flux). Log compression and several bands
/// mean a snare, a hi-hat or a synth stab counts as much as a kick, and loud passages don't drown quiet ones. Time is
/// counted in samples, so the result is the same however the audio is chopped into blocks.
/// </summary>
internal sealed class OnsetEnvelope
{
    public const int FrameSize = 1024;
    public const int Hop = 512;
    private const double Gamma = 1000;      // log(1 + Gamma * magnitude)
    private static readonly double[] EdgesHz = { 30, 120, 300, 800, 2000, 5000, 12000 };

    private readonly int _sampleRate;
    private readonly Fft _fft = new(FrameSize);
    private readonly float[] _window = new float[FrameSize];
    private readonly float[] _re = new float[FrameSize], _im = new float[FrameSize];
    private readonly int[] _lo, _hi;
    private readonly float[] _prev;
    private readonly List<float> _pending = new();
    private long _consumed;
    private int _pos;
    private int _frames;

    /// <summary>Raised per frame with (time of the frame's centre, time of its last sample, onset strength), in
    /// seconds since the first sample. The centre time is when the value says something started; the end time is how
    /// far the audio has been heard when it is raised.</summary>
    public event Action<double, double, float>? Frame;

    public OnsetEnvelope(int sampleRate)
    {
        _sampleRate = sampleRate;
        for (int i = 0; i < FrameSize; i++) _window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (FrameSize - 1)));
        int bands = EdgesHz.Length - 1;
        _lo = new int[bands]; _hi = new int[bands]; _prev = new float[bands];
        double binHz = (double)sampleRate / FrameSize;
        for (int b = 0; b < bands; b++)
        {
            _hi[b] = Math.Min(FrameSize / 2 - 1, Math.Max(1, (int)Math.Round(EdgesHz[b + 1] / binHz) - 1));
            _lo[b] = Math.Min(_hi[b], Math.Max(1, (int)Math.Round(EdgesHz[b] / binHz)));
        }
    }

    public double HopSeconds => (double)Hop / _sampleRate;

    public void Process(ReadOnlySpan<float> mono)
    {
        foreach (float s in mono) _pending.Add(s);
        while (_pending.Count - _pos >= FrameSize)
        {
            ProcessFrame();
            _pos += Hop;
        }
        if (_pos > 0)
        {
            _pending.RemoveRange(0, _pos);
            _consumed += _pos;
            _pos = 0;
        }
    }

    private void ProcessFrame()
    {
        for (int i = 0; i < FrameSize; i++) { _re[i] = _pending[_pos + i] * _window[i]; _im[i] = 0; }
        _fft.Transform(_re, _im);

        float flux = 0;
        for (int b = 0; b < _lo.Length; b++)
        {
            double sum = 0;
            for (int bin = _lo[b]; bin <= _hi[b]; bin++) sum += Math.Sqrt(_re[bin] * _re[bin] + _im[bin] * _im[bin]);
            float level = (float)Math.Log(1 + Gamma * sum / FrameSize);
            if (_frames > 0 && level > _prev[b]) flux += level - _prev[b];
            _prev[b] = level;
        }
        _frames++;

        long start = _consumed + _pos;
        Frame?.Invoke((start + FrameSize / 2.0) / _sampleRate, (start + (double)FrameSize) / _sampleRate, flux);
    }
}
