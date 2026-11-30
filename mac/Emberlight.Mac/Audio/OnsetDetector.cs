namespace Emberlight.Mac;

/// <summary>
/// Finds "something just hit" moments (kick drums, mostly) in a mono audio stream: low-band spectral flux (how much
/// the 30-300 Hz spectrum grew since the previous frame) against an adaptive threshold (mean + 1.5 standard
/// deviations over the last second), picked at local peaks with a minimum gap between onsets. Time is counted in
/// samples, so results are deterministic and independent of how the audio is chopped into blocks.
/// </summary>
internal sealed class OnsetDetector
{
    public const int FrameSize = 2048;
    public const int Hop = 512;
    private const int HistoryFrames = 90;          // about one second at 48 kHz
    private const double Sensitivity = 1.5;
    private const float MinFlux = 1e-4f;           // below this nothing counts, however quiet the history is
    private const double MinGapSeconds = 0.2;      // no onsets closer than 300 BPM

    private readonly int _sampleRate;
    private readonly Fft _fft = new(FrameSize);
    private readonly float[] _window = new float[FrameSize];
    private readonly float[] _re = new float[FrameSize], _im = new float[FrameSize];
    private readonly float[] _prevMag = new float[FrameSize / 2 + 1];
    private readonly int _lowBin, _highBin;
    private readonly List<float> _pending = new();
    private readonly Queue<float> _history = new();
    private long _consumed;                         // samples dropped from the front of _pending so far
    private int _pos;                               // start of the next frame within _pending
    private int _frames;
    private float _f0, _f1, _f2;
    private double _time1;                          // time of the frame _f1 came from
    private double _lastOnset = double.NegativeInfinity;

    /// <summary>Raised with (time in seconds since the first sample, flux strength) for each onset found.</summary>
    public event Action<double, float>? Onset;

    public OnsetDetector(int sampleRate, double lowHz = 30, double highHz = 300)
    {
        _sampleRate = sampleRate;
        for (int i = 0; i < FrameSize; i++) _window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (FrameSize - 1)));
        double binHz = (double)sampleRate / FrameSize;
        _lowBin = Math.Max(1, (int)Math.Round(lowHz / binHz));
        _highBin = Math.Min(FrameSize / 2, Math.Max(_lowBin, (int)Math.Round(highHz / binHz)));
    }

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
        for (int bin = _lowBin; bin <= _highBin; bin++)
        {
            float mag = MathF.Sqrt(_re[bin] * _re[bin] + _im[bin] * _im[bin]) / FrameSize;
            float d = mag - _prevMag[bin];
            if (d > 0) flux += d;
            _prevMag[bin] = mag;
        }

        double frameTime = (_consumed + _pos + FrameSize / 2.0) / _sampleRate;
        _history.Enqueue(flux);
        if (_history.Count > HistoryFrames) _history.Dequeue();

        _f0 = _f1; _f1 = _f2; _f2 = flux;
        double time1 = _time1;
        _time1 = frameTime;
        _frames++;
        // The first frames compare against an empty "previous spectrum" and would always look like a big onset.
        if (_frames < 4) return;

        // Peak picking needs one frame of look-ahead: _f1 is the candidate, _f0/_f2 its neighbours.
        if (_f1 > _f0 && _f1 >= _f2 && _f1 > MinFlux && _f1 > Threshold() && time1 - _lastOnset >= MinGapSeconds)
        {
            _lastOnset = time1;
            Onset?.Invoke(time1, _f1);
        }
    }

    private float Threshold()
    {
        double sum = 0, sumSq = 0;
        foreach (float f in _history) { sum += f; sumSq += (double)f * f; }
        double n = _history.Count;
        double mean = sum / n;
        double std = Math.Sqrt(Math.Max(0, sumSq / n - mean * mean));
        return (float)(mean + Sensitivity * std);
    }
}
