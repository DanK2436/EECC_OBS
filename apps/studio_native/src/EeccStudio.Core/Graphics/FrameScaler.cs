namespace EeccStudio.Core.Graphics;

/// <summary>
/// Redimensionnement bicubique (Catmull-Rom) d'images 24 bits, réparti sur tous les cœurs.
/// GDI+ mettait une quarantaine de millisecondes pour agrandir une image 720p en 1080p,
/// plus que la durée d'une image à 30 i/s.
/// </summary>
public static class FrameScaler
{
    private const int One = 1 << 14;

    /// <summary>
    /// Étire la fenêtre (<paramref name="left"/>, <paramref name="top"/>, <paramref name="cropWidth"/>,
    /// <paramref name="cropHeight"/>) de la source sur toute l'image de destination.
    /// Les deux images sont en 3 octets par pixel.
    /// </summary>
    public static unsafe void Resize(
        nint source, int sourceWidth, int sourceHeight, int sourceStride,
        nint target, int width, int height, int targetStride,
        double left, double top, double cropWidth, double cropHeight)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0 || width <= 0 || height <= 0)
            throw new ArgumentException("Dimensions d'image invalides.");
        if (sourceStride < (long)sourceWidth * 3 || targetStride < (long)width * 3)
            throw new ArgumentException("Dimensions d'image invalides.");
        if (!(cropWidth > 0) || !(cropHeight > 0))
            throw new ArgumentException("Fenêtre de recadrage vide.");

        var across = Axis(sourceWidth, width, left, cropWidth);
        var down = Axis(sourceHeight, height, top, cropHeight);

        // Seules les lignes de la source réellement utilisées passent la première passe.
        var first = down.Index[0];
        var last = down.Index[^1];
        var rowLength = width * 3;
        var rows = System.Buffers.ArrayPool<short>.Shared.Rent((last - first + 1) * rowLength);
        try
        {
            // Passe horizontale : 6 bits de précision en plus sont conservés.
            Parallel.For(first, last + 1, y =>
            {
                var line = (byte*)source + (long)y * sourceStride;
                var output = (y - first) * rowLength;
                var taps = across.Taps;
                for (var x = 0; x < width; x++)
                {
                    int b = 0, g = 0, r = 0;
                    for (int k = x * taps, end = k + taps; k < end; k++)
                    {
                        var pixel = line + across.Index[k] * 3;
                        var weight = across.Weight[k];
                        b += pixel[0] * weight;
                        g += pixel[1] * weight;
                        r += pixel[2] * weight;
                    }
                    rows[output++] = (short)((b + 128) >> 8);
                    rows[output++] = (short)((g + 128) >> 8);
                    rows[output++] = (short)((r + 128) >> 8);
                }
            });

            // Passe verticale.
            Parallel.For(0, height, () => new int[rowLength], (y, _, sum) =>
            {
                Array.Clear(sum);
                var taps = down.Taps;
                for (int k = y * taps, end = k + taps; k < end; k++)
                {
                    var weight = down.Weight[k];
                    if (weight != 0)
                        Accumulate(rows.AsSpan((down.Index[k] - first) * rowLength, rowLength), weight, sum);
                }
                var line = (byte*)target + (long)y * targetStride;
                for (var i = 0; i < sum.Length; i++)
                    line[i] = (byte)Math.Clamp((sum[i] + (1 << 19)) >> 20, 0, 255);
                return sum;
            }, _ => { });
        }
        finally
        {
            System.Buffers.ArrayPool<short>.Shared.Return(rows);
        }
    }

    private static void Accumulate(ReadOnlySpan<short> row, int weight, int[] sum)
    {
        var i = 0;
        var step = System.Numerics.Vector<short>.Count;
        var half = System.Numerics.Vector<int>.Count;
        for (; i <= row.Length - step; i += step)
        {
            System.Numerics.Vector.Widen(new System.Numerics.Vector<short>(row[i..]), out var low, out var high);
            (new System.Numerics.Vector<int>(sum, i) + low * weight).CopyTo(sum, i);
            (new System.Numerics.Vector<int>(sum, i + half) + high * weight).CopyTo(sum, i + half);
        }
        for (; i < row.Length; i++)
            sum[i] += row[i] * weight;
    }

    /// <summary>Pour chaque pixel produit : les pixels sources lus et leurs poids (total 1 &lt;&lt; 14).</summary>
    private static (int Taps, int[] Index, int[] Weight) Axis(int sourceLength, int length, double start, double span)
    {
        var ratio = span / length;
        // En réduction, le noyau s'élargit pour ne pas sauter de pixels (crénelage).
        var scale = Math.Max(1.0, ratio);
        var taps = (int)Math.Ceiling(4 * scale);
        var index = new int[length * taps];
        var weight = new int[length * taps];
        var values = new double[taps];
        for (var i = 0; i < length; i++)
        {
            var center = start + (i + 0.5) * ratio - 0.5;
            var from = (int)Math.Floor(center - 2 * scale) + 1;
            var total = 0.0;
            for (var k = 0; k < taps; k++)
                total += values[k] = Cubic((from + k - center) / scale);

            var used = 0;
            var largest = 0;
            for (var k = 0; k < taps; k++)
            {
                var slot = i * taps + k;
                index[slot] = Math.Clamp(from + k, 0, sourceLength - 1);
                weight[slot] = (int)Math.Round(values[k] / total * One);
                used += weight[slot];
                if (weight[slot] > weight[i * taps + largest])
                    largest = k;
            }
            weight[i * taps + largest] += One - used;
        }
        return (taps, index, weight);
    }

    private static double Cubic(double x)
    {
        x = Math.Abs(x);
        if (x < 1)
            return (1.5 * x - 2.5) * x * x + 1;
        return x < 2 ? ((-0.5 * x + 2.5) * x - 4) * x + 2 : 0;
    }
}
