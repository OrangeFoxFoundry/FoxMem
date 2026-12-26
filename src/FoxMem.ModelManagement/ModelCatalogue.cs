namespace FoxMem.ModelManagement;

/// <summary>A download pinned to an exact file.</summary>
public sealed record ModelFile(Uri Url, long Bytes, string Sha256);

public sealed record ModelDownload(string Name, string Quantisation, long Bytes, int Layers, string Revision,
    string Sha256)
{
    public string FileName => $"{Name}-{Quantisation}.gguf";
    public string Source => $"https://huggingface.co/Qwen/{Name}-GGUF";
    public string Licence => "Apache-2.0";
    public Uri Url => new($"{Source}/resolve/{Revision}/{FileName}");
    public ModelFile File => new(Url, Bytes, Sha256);

    // Every Qwen3 model here stores 8 heads of 128 keys and values per layer, at 2 bytes each.
    public long ContextBytes(int tokens) => (long)tokens * Layers * 8 * 128 * 2 * 2;
}

public static class ModelCatalogue
{
    public static IReadOnlyList<ModelDownload> Models { get; } =
    [
        new("Qwen3-0.6B", "Q8_0", 639_446_688, 28, "23749fefcc72300e3a2ad315e1317431b06b590a",
            "9465e63a22add5354d9bb4b99e90117043c7124007664907259bd16d043bb031"),
        new("Qwen3-1.7B", "Q8_0", 1_834_426_016, 28, "90862c4b9d2787eaed51d12237eafdfe7c5f6077",
            "061b54daade076b5d3362dac252678d17da8c68f07560be70818cace6590cb1a"),
        new("Qwen3-4B", "Q4_K_M", 2_497_280_256, 36, "bc640142c66e1fdd12af0bd68f40445458f3869b",
            "7485fe6f11af29433bc51cab58009521f205840f5b4ae3a32fa7f92e8534fdf5"),
        new("Qwen3-8B", "Q4_K_M", 5_027_783_488, 36, "7c41481f57cb95916b40956ab2f0b139b296d974",
            "d98cdcbd03e17ce47681435b5150e34c1417f50b5c0019dd560e4882c5745785"),
        new("Qwen3-14B", "Q4_K_M", 9_001_752_960, 40, "530227a7d994db8eca5ab5ced2fb692b614357fd",
            "500a8806e85ee9c83f3ae08420295592451379b4f8cf2d0f41c15dffeb6b81f0"),
    ];
}
