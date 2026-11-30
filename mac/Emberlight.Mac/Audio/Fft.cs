namespace Emberlight.Mac;

/// <summary>A small in-place radix-2 FFT, so beat detection needs no Accelerate/vDSP P/Invoke and can be unit tested
/// (this file is linked into <c>Emberlight.Mac.Tests</c>). Size must be a power of two.</summary>
internal sealed class Fft
{
    private readonly int _n;
    private readonly float[] _cos, _sin;
    private readonly int[] _rev;

    public Fft(int size)
    {
        if (size < 2 || (size & (size - 1)) != 0) throw new ArgumentException("FFT size must be a power of two", nameof(size));
        _n = size;
        _cos = new float[size / 2];
        _sin = new float[size / 2];
        for (int i = 0; i < size / 2; i++)
        {
            double angle = -2 * Math.PI * i / size;
            _cos[i] = (float)Math.Cos(angle);
            _sin[i] = (float)Math.Sin(angle);
        }
        int bits = System.Numerics.BitOperations.TrailingZeroCount(size);
        _rev = new int[size];
        for (int i = 0; i < size; i++)
        {
            int r = 0;
            for (int b = 0; b < bits; b++) if ((i & (1 << b)) != 0) r |= 1 << (bits - 1 - b);
            _rev[i] = r;
        }
    }

    public int Size => _n;

    /// <summary>Forward transform of <paramref name="re"/> + i·<paramref name="im"/> (both of length <see cref="Size"/>), in place.</summary>
    public void Transform(float[] re, float[] im)
    {
        for (int i = 0; i < _n; i++)
        {
            int j = _rev[i];
            if (j > i)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (int len = 2; len <= _n; len <<= 1)
        {
            int half = len / 2, step = _n / len;
            for (int i = 0; i < _n; i += len)
            {
                for (int k = 0; k < half; k++)
                {
                    float wr = _cos[k * step], wi = _sin[k * step];
                    int a = i + k, b = a + half;
                    float tr = re[b] * wr - im[b] * wi;
                    float ti = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                }
            }
        }
    }
}
