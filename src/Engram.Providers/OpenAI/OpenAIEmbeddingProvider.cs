using System.Net.Http.Json;
using System.Text.Json;
using Engram.Core.Abstractions;

namespace Engram.Providers.OpenAI;

public sealed class OpenAiEmbeddingProvider(
    HttpClient httpClient,
    EmbeddingProviderOptions options)
    : IEmbeddingProvider
{
    public string SpaceId => options.SpaceId;

    public int Dimensions => options.Dimensions;

    public async Task<float[]> EmbedAsync(
        string text,
        EmbeddingPurpose purpose,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        var prefix = purpose switch
        {
            EmbeddingPurpose.Document =>
                options.DocumentPrefix,

            EmbeddingPurpose.Query =>
                options.QueryPrefix,

            _ => throw new ArgumentOutOfRangeException(
                nameof(purpose))
        };

        var request = new
        {
            model = options.Model,
            input = prefix + text,
            encoding_format = "float"
        };

        using var response = await httpClient.PostAsJsonAsync(
            "embeddings",
            request,
            cancellationToken);

        response.EnsureSuccessStatusCode();

        await using var stream =
            await response.Content.ReadAsStreamAsync(
                cancellationToken);

        using var document = await JsonDocument.ParseAsync(
            stream,
            cancellationToken: cancellationToken);

        var data = document.RootElement.GetProperty("data");

        if (data.GetArrayLength() != 1)
        {
            throw new InvalidDataException(
                "Expected exactly one embedding.");
        }

        var embedding = data[0].GetProperty("embedding");

        if (embedding.GetArrayLength() != Dimensions)
        {
            throw new InvalidDataException(
                $"Expected {Dimensions} dimensions, " +
                $"received {embedding.GetArrayLength()}.");
        }

        var vector = new float[Dimensions];

        var index = 0;
        double squaredNorm = 0;

        foreach (var element in embedding.EnumerateArray())
        {
            var value = element.GetSingle();

            if (!float.IsFinite(value))
            {
                throw new InvalidDataException(
                    "Embedding contains invalid values.");
            }

            vector[index++] = value;
            squaredNorm += (double)value * value;
        }

        if (squaredNorm <= 0)
        {
            throw new InvalidDataException(
                "Embedding has zero magnitude.");
        }

        return vector;
    }
}