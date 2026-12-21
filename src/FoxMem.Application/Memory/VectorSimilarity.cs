using System.Numerics;

namespace FoxMem.Application.Memory;

public static class VectorSimilarity
{
    public static double Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length || a.IsEmpty)
        {
            throw new ArgumentException(
                "Vectors must have matching non-zero dimensions.");
        }

        double dot = 0;
        double normA = 0;
        double normB = 0;

        var width = Vector<float>.Count;
        var i = 0;

        if (Vector.IsHardwareAccelerated)
        {
            for (; i <= a.Length - width; i += width)
            {
                var va = new Vector<float>(
                    a.Slice(i, width));

                var vb = new Vector<float>(
                    b.Slice(i, width));

                dot += Vector.Dot(va, vb);
                normA += Vector.Dot(va, va);
                normB += Vector.Dot(vb, vb);
            }
        }

        // Process any remaining elements.
        for (; i < a.Length; i++)
        {
            dot += (double)a[i] * b[i];
            normA += (double)a[i] * a[i];
            normB += (double)b[i] * b[i];
        }

        if (normA <= 0 || normB <= 0)
        {
            return 0;
        }

        var similarity =
            dot / (Math.Sqrt(normA) * Math.Sqrt(normB));

        return double.IsFinite(similarity)
            ? Math.Clamp(similarity, -1.0, 1.0)
            : 0;
    }
}
