namespace FoxMem.Benchmark;

internal sealed record BenchmarkResult(
    DateTimeOffset StartedAt,
    string ChatModel,
    string EmbeddingModel,
    string DatasetHash,
    IReadOnlyList<SectionResult> Sections);

internal sealed record SectionResult(string Name, double Seconds, Metric[] Metrics, IReadOnlyList<CaseResult> Cases);

internal sealed record Metric(string Name, int Passed, int Total);

/// <param name="Output">What FoxMem returned, so that a person can check the scoring.</param>
/// <param name="Problems">Why the case lost marks. Empty when it was right.</param>
internal sealed record CaseResult(string Name, string[] Output, string[] Problems);
