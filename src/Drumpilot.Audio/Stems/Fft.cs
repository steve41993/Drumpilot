namespace Drumpilot.Audio.Stems;

/// <summary>An in-place radix-2 complex FFT; the inverse scales by 1/n (Spleeter's STFT, #68).</summary>
internal static class Fft
{
    public static void Transform(double[] re, double[] im, bool inverse)
    {
        var n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
                j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            var angle = 2 * Math.PI / len * (inverse ? 1 : -1);
            var (wr, wi) = (Math.Cos(angle), Math.Sin(angle));
            var half = len / 2;
            for (var i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (var k = 0; k < half; k++)
                {
                    var (ar, ai) = (re[i + k], im[i + k]);
                    var (xr, xi) = (re[i + k + half], im[i + k + half]);
                    var (br, bi) = (xr * cr - xi * ci, xr * ci + xi * cr);
                    (re[i + k], im[i + k]) = (ar + br, ai + bi);
                    (re[i + k + half], im[i + k + half]) = (ar - br, ai - bi);
                    (cr, ci) = (cr * wr - ci * wi, cr * wi + ci * wr);
                }
            }
        }
        if (!inverse)
            return;
        for (var i = 0; i < n; i++)
        {
            re[i] /= n;
            im[i] /= n;
        }
    }
}
