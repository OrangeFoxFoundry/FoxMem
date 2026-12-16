using System.Buffers.Binary;

namespace Engram.Storage.Sqlite;

internal static class VectorSerializer
{
    public static byte[] Serialize(float[] vector)
    {
        if (vector.Length == 0 ||
            vector.Any(value => !float.IsFinite(value)))
        {
            throw new ArgumentException(
                "Invalid embedding vector.",
                nameof(vector));
        }

        var bytes = new byte[
            checked(vector.Length * sizeof(float))];

        for (var i = 0; i < vector.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(
                bytes.AsSpan(i * sizeof(float), sizeof(float)),
                vector[i]);
        }

        return bytes;
    }

    public static float[] Deserialize(
        byte[] bytes,
        int dimensions)
    {
        if (dimensions <= 0 ||
            bytes.Length != (long)dimensions * sizeof(float))
        {
            throw new InvalidDataException(
                "Invalid embedding dimensions.");
        }

        var vector = new float[dimensions];

        for (var i = 0; i < dimensions; i++)
        {
            vector[i] =
                BinaryPrimitives.ReadSingleLittleEndian(
                    bytes.AsSpan(
                        i * sizeof(float),
                        sizeof(float)));

            if (!float.IsFinite(vector[i]))
            {
                throw new InvalidDataException(
                    "Invalid embedding value.");
            }
        }

        return vector;
    }
}