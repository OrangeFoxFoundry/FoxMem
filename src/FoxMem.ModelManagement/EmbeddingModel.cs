namespace FoxMem.ModelManagement;

/// <summary>The embedding model that FoxMem's vector settings are built around.</summary>
public static class EmbeddingModel
{
    // Saved vectors are labelled as coming from the f16 file, so do not swap in a smaller version.
    private const string FileName = "nomic-embed-text-v1.5.f16.gguf";

    public static ModelFile Download { get; } = new(
        new Uri("https://huggingface.co/nomic-ai/nomic-embed-text-v1.5-GGUF/resolve/" +
            $"0188c9bf409793f810680a5a431e7b899c46104c/{FileName}"),
        274_290_560, "f7af6f66802f4df86eda10fe9bbcfc75c39562bed48ef6ace719a251cf1c2fdb");

    public static string DefaultPath => Path.Combine(ModelLibrary.DefaultFolder, FileName);

    public static string Partial(string path) => path + ".part";

    /// <summary>Downloads and checks the model. Cancelling keeps the partial file so the next call can resume.</summary>
    public static Task DownloadAsync(HttpClient client, string path, CancellationToken ct) =>
        DownloadAsync(client, Download, path, ct);

    internal static async Task DownloadAsync(HttpClient client, ModelFile model, string path, CancellationToken ct)
    {
        var partial = Partial(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            await ModelTransfer.FetchAsync(client, model, partial, ct);
        }
        catch (InvalidDataException)
        {
            // Resuming would only repeat the failure.
            File.Delete(partial);
            throw;
        }

        File.Move(partial, path);
    }
}
