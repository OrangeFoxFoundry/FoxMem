using System.Globalization;
using System.Text.RegularExpressions;

namespace FoxMem.ModelManagement;

public enum ModelFit { Gpu, Slower, TooLarge }

/// <param name="Shared">The GPU borrows system RAM instead of having its own memory.</param>
public sealed record GpuDevice(string Id, string Name, long Bytes, bool Shared);

/// <summary>Describes this computer so that models can be rated on it. Nothing here leaves the machine.</summary>
public sealed partial record HardwareInfo(GpuDevice[] Gpus, long Ram)
{
    private const long Gibibyte = 1L << 30;
    // llama-server keeps 1 GiB of each GPU free. The rest covers the desktop and working buffers.
    private const long GpuReserve = 2 * Gibibyte;
    // Leaves room for the operating system, FoxMem and the embedding model.
    private const long RamReserve = 4 * Gibibyte;
    // Larger models reply too slowly to suggest once they spill out of GPU memory.
    private const long SlowLimit = 3_000_000_000;

    /// <summary>
    /// Estimates how a model would run. This uses total memory, because free memory drops while a model is loaded.
    /// </summary>
    public ModelFit Fit(ModelDownload model, int contextSize)
    {
        // A GPU can appear once per backend, so count only the backend that offers the most.
        // Shared memory is already part of the RAM figure.
        var gpu = Gpus.Where(device => !device.Shared)
            .GroupBy(device => device.Id.TrimEnd("0123456789".ToCharArray()))
            .Select(backend => backend.Sum(device => Math.Max(0, device.Bytes - GpuReserve)))
            .DefaultIfEmpty().Max();
        var needed = model.Bytes + model.ContextBytes(contextSize);
        if (needed <= gpu)
        {
            return ModelFit.Gpu;
        }

        return needed <= gpu + Math.Max(0, Ram - RamReserve) ? ModelFit.Slower : ModelFit.TooLarge;
    }

    /// <summary>Picks the largest model that should reply at a comfortable speed.</summary>
    public ModelDownload? Suggest(IEnumerable<ModelDownload> models, int contextSize) =>
        models.Where(model => Fit(model, contextSize) switch
        {
            ModelFit.Gpu => true,
            ModelFit.Slower => model.Bytes <= SlowLimit,
            _ => false
        }).MaxBy(model => model.Bytes);

    /// <summary>Reads the output of <c>llama-server --list-devices</c>.</summary>
    internal static GpuDevice[] ParseDevices(string output) =>
        output.Split('\n', StringSplitOptions.TrimEntries).Distinct()
            .Select(line => DeviceLine().Match(line))
            .Where(match => match.Success)
            .Select(match => new GpuDevice(match.Groups["id"].Value, match.Groups["name"].Value,
                long.Parse(match.Groups["total"].Value, CultureInfo.InvariantCulture) << 20,
                IsShared(match.Groups["name"].Value)))
            .Where(device => device.Bytes > 0)
            .ToArray();

    // llama-server does not say which GPUs are integrated, so this goes by how vendors name them.
    private static bool IsShared(string name) => IntegratedName().IsMatch(name) && !DedicatedName().IsMatch(name);

    [GeneratedRegex(@"^(?<id>\w+): (?<name>.+) \((?<total>\d{1,9}) MiB, \d+ MiB free\)$")]
    private static partial Regex DeviceLine();

    [GeneratedRegex(@"\bGraphics\b|\bApple\b|\bArc\b.*\b\d{3}[TV]\b", RegexOptions.IgnoreCase)]
    private static partial Regex IntegratedName();

    [GeneratedRegex(@"\bNVIDIA\b|\bRX\b|\bPro\b|\bArc\b.*\b[AB]\d{2,3}M?\b", RegexOptions.IgnoreCase)]
    private static partial Regex DedicatedName();
}
