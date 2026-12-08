namespace Emberlight.Core;

/// <summary>Pure sample-format helpers for audio capture: interleaved channels to mono, and a streaming resampler.</summary>
public static class AudioConvert
{
    /// <summary>Averages interleaved frames of <paramref name="channels"/> samples into one mono sample each.
    /// A trailing partial frame is ignored.</summary>
    public static float[] ToMono(ReadOnlySpan<float> interleaved, int channels)
    {
        if (channels < 1) throw new ArgumentOutOfRangeException(nameof(channels));
        int frames = interleaved.Length / channels;
        var mono = new float[frames];
        if (channels == 1) { interleaved[..frames].CopyTo(mono); return mono; }
        for (int f = 0; f < frames; f++)
        {
            float sum = 0;
            int at = f * channels;
            for (int c = 0; c < channels; c++) sum += interleaved[at + c];
            mono[f] = sum / channels;
        }
        return mono;
    }
}

/// <summary>
/// Converts a stream of mono blocks from one sample rate to another by linear interpolation, carrying the position
/// across blocks so block boundaries leave no gaps or repeats. Quality is plenty for onset detection, which only
/// looks at energy in bands well below the new Nyquist.
/// </summary>
public sealed class StreamResampler
{
    private readonly double _step;          // input samples per output sample
    private double _position;               // next output sample's place, in input samples, relative to the block start
    private float _last;                    // last input sample of the previous block (position -1)
    private bool _hasLast;

    public StreamResampler(int fromRate, int toRate)
    {
        if (fromRate <= 0 || toRate <= 0) throw new ArgumentOutOfRangeException(nameof(fromRate));
        _step = (double)fromRate / toRate;
    }

    public float[] Process(ReadOnlySpan<float> input)
    {
        var output = new List<float>((int)(input.Length / _step) + 2);
        // Output sample at position p lies between input[floor(p)] and input[floor(p) + 1]; index -1 is the carried sample.
        while (true)
        {
            int i = (int)Math.Floor(_position);
            if (i + 1 >= input.Length) break;
            float a = i >= 0 ? input[i] : (_hasLast ? _last : input[0]);
            float b = input[i + 1];
            float frac = (float)(_position - i);
            output.Add(a + (b - a) * frac);
            _position += _step;
        }
        if (input.Length > 0)
        {
            _last = input[^1];
            _hasLast = true;
            _position -= input.Length;
        }
        return output.ToArray();
    }
}
