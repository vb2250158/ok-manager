using System.Numerics;

namespace ScriptManager.Core.Services;

/// <summary>
/// The same contrast, correlation and RGB checks as the single-reference matcher. Cache the
/// reference statistics and compute the observed luminance only once for all lighting variants.
/// </summary>
internal sealed class ClaimIdentityReference
{
    private readonly byte[] _bgr;
    private readonly int[] _luma;
    private readonly double _sum;
    private readonly double _variance;

    public ClaimIdentityReference(byte[] bgr)
    {
        _bgr = bgr;
        _luma = new int[bgr.Length / 3];
        (_sum, _variance) = Measure(bgr, _luma);
    }

    private static (double Sum, double Variance) Measure(byte[] bgr, Span<int> luma)
    {
        double sum = 0, squares = 0;
        for (int i = 0, j = 0; i < luma.Length; i++, j += 3)
        {
            int value = (29 * bgr[j] + 150 * bgr[j + 1] + 77 * bgr[j + 2]) >> 8;
            luma[i] = value;
            sum += value;
            squares += value * value;
        }
        return (sum, squares - sum * sum / luma.Length);
    }

    public static bool Filter(byte[] bgr, ClaimIdentityReference[] references, Span<bool> eligible, bool lastRegion)
    {
        int count = bgr.Length / 3;
        Span<int> luma = count <= 2048 ? stackalloc int[count] : new int[count];
        var (sum, variance) = Measure(bgr, luma);
        if (variance < 64 * count) return false;
        bool any = false;
        for (int i = 0; i < references.Length; i++)
        {
            if (!eligible[i]) continue;
            eligible[i] = references[i].Matches(bgr, luma, sum, variance);
            if (!eligible[i]) continue;
            if (lastRegion) return true;
            any = true;
        }
        return any;
    }

    private bool Matches(byte[] bgr, ReadOnlySpan<int> luma, double sum, double variance)
    {
        if (_variance < 64 * luma.Length) return false;
        long product = 0;
        int i = 0;
        for (; i <= luma.Length - Vector<int>.Count; i += Vector<int>.Count)
            product += Vector.Dot(new Vector<int>(luma[i..]), new Vector<int>(_luma, i));
        for (; i < luma.Length; i++) product += luma[i] * _luma[i];
        if (product - sum * _sum / luma.Length < .99 * Math.Sqrt(variance * _variance)) return false;

        int difference = 0;
        i = 0;
        for (; i <= bgr.Length - Vector<byte>.Count; i += Vector<byte>.Count)
        {
            var a = new Vector<byte>(bgr, i);
            var b = new Vector<byte>(_bgr, i);
            var delta = Vector.Max(a, b) - Vector.Min(a, b);
            difference += Vector.Sum(Vector.WidenLower(delta)) + Vector.Sum(Vector.WidenUpper(delta));
        }
        for (; i < bgr.Length; i++) difference += Math.Abs(bgr[i] - _bgr[i]);
        return difference <= 18 * bgr.Length;
    }
}
