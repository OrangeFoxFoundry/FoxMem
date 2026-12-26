using FoxMem.ModelManagement;

namespace FoxMem.Tests.Models;

public sealed class HardwareInfoTests
{
    private const long Gibibyte = 1L << 30;

    private static HardwareInfo Computer(int gpu, int ram) =>
        new(gpu == 0 ? [] : [new GpuDevice("Vulkan0", "Demo", gpu * Gibibyte, false)], ram * Gibibyte);

    private static ModelDownload Model(string name) => ModelCatalogue.Models.Single(m => m.Name == name);

    [Theory]
    [InlineData(16, 16, "Qwen3-14B")]
    [InlineData(12, 16, "Qwen3-14B")]
    [InlineData(8, 16, "Qwen3-8B")]
    [InlineData(6, 16, "Qwen3-4B")]
    [InlineData(4, 16, "Qwen3-4B")]
    [InlineData(0, 32, "Qwen3-4B")]
    [InlineData(0, 6, "Qwen3-0.6B")]
    [InlineData(0, 4, null)]
    public void SuggestsAModelForTheComputer(int gpu, int ram, string? expected) =>
        Assert.Equal(expected, Computer(gpu, ram).Suggest(ModelCatalogue.Models, 8192)?.Name);

    [Theory]
    [InlineData(12, 16, ModelFit.Gpu)]
    [InlineData(8, 16, ModelFit.Slower)]
    [InlineData(0, 16, ModelFit.Slower)]
    [InlineData(0, 8, ModelFit.TooLarge)]
    public void RatesALargeModel(int gpu, int ram, ModelFit expected) =>
        Assert.Equal(expected, Computer(gpu, ram).Fit(Model("Qwen3-14B"), 8192));

    [Fact]
    public void ALongerContextNeedsMoreMemory()
    {
        var computer = Computer(12, 16);
        Assert.Equal(ModelFit.Gpu, computer.Fit(Model("Qwen3-14B"), 8192));
        Assert.Equal(ModelFit.Slower, computer.Fit(Model("Qwen3-14B"), 32768));
    }

    [Fact]
    public void ReadsDevicesAndIgnoresOtherOutput()
    {
        const string output = """
            Available devices:
              Vulkan0: AMD Radeon RX 9060 XT (16304 MiB, 15419 MiB free)
              Vulkan1: AMD Radeon 780M Graphics (RADV PHOENIX) (8192 MiB, 8000 MiB free)
              BLAS0: OpenBLAS (0 MiB, 0 MiB free)
              Vulkan0: AMD Radeon RX 9060 XT (16304 MiB, 15419 MiB free)
            """;
        Assert.Equal(
        [
            new GpuDevice("Vulkan0", "AMD Radeon RX 9060 XT", 16304L << 20, false),
            new GpuDevice("Vulkan1", "AMD Radeon 780M Graphics (RADV PHOENIX)", 8192L << 20, true)
        ], HardwareInfo.ParseDevices(output.ReplaceLineEndings("\r\n")));
        Assert.Empty(HardwareInfo.ParseDevices("Available devices:\n"));
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 4060 Laptop GPU", false)]
    [InlineData("AMD Radeon PRO W7800", false)]
    [InlineData("Intel(R) Arc(TM) A770 Graphics", false)]
    [InlineData("Intel(R) Arc(TM) B580 Graphics", false)]
    [InlineData("Intel(R) Arc(TM) Graphics", true)]
    [InlineData("Intel(R) Arc(TM) 140V GPU (16GB)", true)]
    [InlineData("Intel(R) UHD Graphics 770", true)]
    [InlineData("AMD Radeon(TM) Graphics", true)]
    [InlineData("Apple M3", true)]
    public void RecognisesIntegratedGraphics(string name, bool shared) =>
        Assert.Equal(shared, Assert.Single(HardwareInfo.ParseDevices($"GPU0: {name} (8192 MiB, 8000 MiB free)")).Shared);

    [Fact]
    public void SharedMemoryIsNotCountedTwice()
    {
        var computer = new HardwareInfo([new GpuDevice("Vulkan0", "Demo", 8 * Gibibyte, true)], 12 * Gibibyte);
        Assert.Equal(ModelFit.Slower, computer.Fit(Model("Qwen3-4B"), 8192));
        Assert.Equal(ModelFit.TooLarge, computer.Fit(Model("Qwen3-14B"), 8192));
    }

    [Fact]
    public void AddsUpMatchingGpusButNotTheSameGpuTwice()
    {
        static HardwareInfo Pair(string first, string second) => new(
            [new GpuDevice(first, "Demo", 8 * Gibibyte, false), new GpuDevice(second, "Demo", 8 * Gibibyte, false)],
            16 * Gibibyte);

        Assert.Equal(ModelFit.Gpu, Pair("CUDA0", "CUDA1").Fit(Model("Qwen3-14B"), 8192));
        Assert.Equal(ModelFit.Slower, Pair("CUDA0", "Vulkan0").Fit(Model("Qwen3-14B"), 8192));
    }
}
