using FoxMem.Application.Memory;
using FoxMem.Benchmark;

namespace FoxMem.Tests.Benchmark;

/// <summary>Checks the benchmark's data and scoring. The benchmark itself needs real models and is run by hand.</summary>
public sealed class BenchmarkDataTests
{
    private static readonly ExtractionCase Case = new("Example", "I'm learning the cello and might buy a kiln.",
    [
        new ExpectedFact(["cello"]),
        new ExpectedFact(["kiln", "might|considering"], Optional: true)
    ]);

    [Fact]
    public void Dataset_LoadsAndPassesTheMessagePolicy()
    {
        var data = BenchmarkData.Load(Path.Combine(AppContext.BaseDirectory, "dataset.json"));
        var policy = new GeneralMemoryExtractionPolicy();

        Assert.All(data.Extraction, item => Assert.True(policy.CanProcess(item.Message), item.Name));
        Assert.All(data.Extraction.SelectMany(item => item.Facts), fact => Assert.NotEmpty(fact.Patterns));
    }

    [Fact]
    public void Load_RejectsUnknownMemoryKey()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                {
                  "memories": [], "extraction": [], "duplicates": [],
                  "retrieval": [{ "question": "Which IDE do I use?", "relevant": ["editer"] }]
                }
                """);

            var exception = Assert.Throws<InvalidDataException>(() => BenchmarkData.Load(path));
            Assert.Contains("editer", exception.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Compare_DoesNotRequireOptionalFact()
    {
        var (missed, unexpected) = Case.Compare(["User is learning the CELLO."]);

        Assert.Empty(missed);
        Assert.Empty(unexpected);
    }

    [Fact]
    public void Compare_ReportsMissedAndUnexpectedFacts()
    {
        var (missed, unexpected) = Case.Compare(["User owns a kiln.", "User is considering a kiln."]);

        Assert.Equal(["cello"], Assert.Single(missed).Patterns);
        Assert.Equal(["User owns a kiln."], unexpected);
    }
}
