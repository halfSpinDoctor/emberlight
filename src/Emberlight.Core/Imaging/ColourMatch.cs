using System.Numerics;

namespace Emberlight.Core;

/// <summary>
/// Puts the original picture's broad colours back into an upscaled picture (Real-ESRGAN, and more so its 8-bit version,
/// drifts: colours come out a little less saturated and shifted away from yellow, by different amounts in different pictures;
/// measured in the mac branch's mac/tools/upscalepy/README.md "Colour audit"). Back-projection: the upscale shrunk by 2 should be the original, so the
/// difference (original minus the 2x2 average of the result) is averaged over 2x2 source pixels, blurred (Gaussian, <see cref="Sigma"/>
/// of those blocks, so only broad colour and tone are corrected and the model's detail is left alone), enlarged 4x and added to the result.
/// Working on the half-size field makes it about four times cheaper than blurring at source resolution, with the same accuracy (prototype
/// in colour_fix_proto.py). On the 32 held-out test crops it took the colour error (dE of blurred copies) from 1.87 to 0.35 on average and
/// 4.57 to 0.46 at worst, and PSNR went up 1 dB.
/// Both pictures are RGBA, 4 bytes a pixel; the result is <c>2 w x 2 h</c>.
/// </summary>
public static class ColourMatch
{
    /// <summary>Blur of the correction, in 2x2-pixel blocks (so twice that in source pixels). 0 would match the original exactly but
    /// bring back its noise, and looks soft and ghosted; 0.75 to 1.5 look the same and clean, and 1 is the cheap compromise.</summary>
    public const float Sigma = 1f;
    private const int Radius = 4;   // 4 sigma, like scipy's default

    private static readonly float[] Kernel = MakeKernel();

    private static float[] MakeKernel()
    {
        var k = new float[2 * Radius + 1];
        float sum = 0;
        for (int i = -Radius; i <= Radius; i++) sum += k[i + Radius] = MathF.Exp(-0.5f * i * i / (Sigma * Sigma));
        for (int i = 0; i < k.Length; i++) k[i] /= sum;
        return k;
    }

    /// <summary>Half-sample symmetric reflection of an index into 0..n-1 (d c b a | a b c d | d c b a).</summary>
    private static int Reflect(int i, int n)
    {
        if (n == 1) return 0;
        int period = 2 * n;
        i %= period; if (i < 0) i += period;
        return i < n ? i : period - 1 - i;
    }

    /// <summary>Corrects <paramref name="result"/> (<paramref name="width"/> x 2 by <paramref name="height"/> x 2 pixels) in place so that its broad colour matches
    /// <paramref name="original"/> (<paramref name="width"/> x <paramref name="height"/>).</summary>
    public static void Apply(byte[] result, byte[] original, int width, int height)
    {
        int w = width, h = height, ow = 2 * w, oh = 2 * h;
        int fw = (w + 1) / 2, fh = (h + 1) / 2, fRow = fw * 3;   // the field: one pixel per 2x2 block of source pixels

        // 1. The field: per block, the mean of (original - 2x2 average of the result) over its source pixels.
        var field = new float[fh * fRow];
        Parallel.For(0, fh, i =>
        {
            for (int j = 0; j < fw; j++)
            {
                float s0 = 0, s1 = 0, s2 = 0; int n = 0;
                for (int y = 2 * i; y < Math.Min(2 * i + 2, h); y++)
                    for (int x = 2 * j; x < Math.Min(2 * j + 2, w); x++)
                    {
                        int a = (2 * y * ow + 2 * x) * 4, b = a + ow * 4, o = (y * w + x) * 4;
                        s0 += original[o] - (result[a] + result[a + 4] + result[b] + result[b + 4]) * 0.25f;
                        s1 += original[o + 1] - (result[a + 1] + result[a + 5] + result[b + 1] + result[b + 5]) * 0.25f;
                        s2 += original[o + 2] - (result[a + 2] + result[a + 6] + result[b + 2] + result[b + 6]) * 0.25f;
                        n++;
                    }
                int f = i * fRow + j * 3;
                field[f] = s0 / n; field[f + 1] = s1 / n; field[f + 2] = s2 / n;
            }
        });

        // 2. Gaussian blur, separable, edges reflected: along the rows, then down the columns.
        var tmp = new float[field.Length];
        Parallel.For(0, fh, i =>
        {
            var padded = new float[(fw + 2 * Radius) * 3];
            for (int p = 0; p < fw + 2 * Radius; p++)
            {
                int sx = Reflect(p - Radius, fw);
                for (int c = 0; c < 3; c++) padded[p * 3 + c] = field[i * fRow + sx * 3 + c];
            }
            for (int j = 0; j < fw; j++)
                for (int c = 0; c < 3; c++)
                {
                    float sum = 0;
                    for (int k = 0; k < Kernel.Length; k++) sum += Kernel[k] * padded[(j + k) * 3 + c];
                    tmp[i * fRow + j * 3 + c] = sum;
                }
        });
        var blurred = new float[field.Length];
        Parallel.For(0, fh, i =>
        {
            var dst = blurred.AsSpan(i * fRow, fRow);
            for (int k = 0; k < Kernel.Length; k++)
            {
                var src = tmp.AsSpan(Reflect(i + k - Radius, fh) * fRow, fRow);
                var g = new Vector<float>(Kernel[k]);
                int p = 0;
                for (; p <= fRow - Vector<float>.Count; p += Vector<float>.Count)
                    (new Vector<float>(dst.Slice(p)) + g * new Vector<float>(src.Slice(p))).CopyTo(dst.Slice(p));
                for (; p < fRow; p++) dst[p] += Kernel[k] * src[p];
            }
        });

        // 3. Enlarge the field 4x (bilinear, pixel centres aligned: result pixel X reads field coordinate (X + 0.5) / 4 - 0.5, clamped) and add it.
        var x0 = new int[ow]; var x1 = new int[ow]; var fx = new float[ow];
        for (int X = 0; X < ow; X++)
        {
            float sx = Math.Clamp((X + 0.5f) / 4 - 0.5f, 0, fw - 1);
            x0[X] = (int)sx * 3; x1[X] = Math.Min((int)sx + 1, fw - 1) * 3; fx[X] = sx - (int)sx;
        }
        Parallel.For(0, oh, () => new float[fRow], (Y, _, row) =>
        {
            float sy = Math.Clamp((Y + 0.5f) / 4 - 0.5f, 0, fh - 1);
            int y0 = (int)sy, y1 = Math.Min(y0 + 1, fh - 1);
            var r0 = blurred.AsSpan(y0 * fRow, fRow); var r1 = blurred.AsSpan(y1 * fRow, fRow);
            var vf = new Vector<float>(sy - y0);
            int p = 0;
            for (; p <= fRow - Vector<float>.Count; p += Vector<float>.Count)
            {
                var a = new Vector<float>(r0.Slice(p));
                (a + (new Vector<float>(r1.Slice(p)) - a) * vf).CopyTo(row, p);
            }
            for (; p < fRow; p++) row[p] = r0[p] + (r1[p] - r0[p]) * (sy - y0);
            int di = Y * ow * 4;
            for (int X = 0; X < ow; X++, di += 4)
            {
                int a = x0[X], b = x1[X]; float wx = fx[X];
                for (int c = 0; c < 3; c++)
                {
                    float v = result[di + c] + row[a + c] + (row[b + c] - row[a + c]) * wx;
                    result[di + c] = (byte)(Math.Clamp(v, 0f, 255f) + 0.5f);
                }
            }
            return row;
        }, _ => { });
    }
}
