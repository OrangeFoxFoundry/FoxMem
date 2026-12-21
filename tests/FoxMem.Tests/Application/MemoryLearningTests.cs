using FoxMem.Application.Memory;
using FoxMem.Storage.Sqlite;
using Xunit;

namespace FoxMem.Tests.Application;

public sealed class MemoryLearningTests
{
    private readonly MemoryExtractionPolicy _policy = new();

    [Fact]
    public void Validate_AcceptsSupportedMemory()
    {
        const string message =
            "I upgraded my RAM to 64 GB";

        var candidate = new MemoryCandidate(
            "computer.ram",
            "64 GB",
            message);

        var memory = _policy.Validate(
            "local", message, candidate);

        Assert.NotNull(memory);
        Assert.Equal("computer.ram", memory.Subject);
        Assert.Equal(
            "User has 64 GB of RAM.",
            memory.Content);
    }

    [Theory]
    [InlineData(
        "computer.ram",
        "128 GB",
        "I upgraded my RAM to 128 GB")]
    [InlineData(
        "computer.password",
        "64 GB",
        "I upgraded my RAM to 64 GB")]
    [InlineData(
        "computer.ram",
        "upgraded",
        "I upgraded my RAM to 64 GB")]
    public void Validate_RejectsInvalidCandidates(
        string subject,
        string value,
        string evidence)
    {
        const string message =
            "I upgraded my RAM to 64 GB";

        var candidate = new MemoryCandidate(
            subject,
            value,
            evidence);

        var memory = _policy.Validate(
            "local", message, candidate);

        Assert.Null(memory);
    }

    [Fact]
    public async Task LearnAsync_RejectsDuplicatesAndConflicts()
    {
        var databasePath = Path.Combine(
            Path.GetTempPath(),
            $"foxmem-{Guid.NewGuid():N}.db");

        try
        {
            var store = new SqliteMemoryStore(
                $"Data Source={databasePath};Pooling=False");

            var extractor = new StubExtractor();

            var service = new MemoryLearningService(
                extractor,
                _policy,
                store);

            const string firstMessage =
                "I upgraded my RAM to 64 GB";

            extractor.Candidate = new MemoryCandidate(
                "computer.ram",
                "64 GB",
                firstMessage);

            var first = await service.LearnAsync(
                "local",
                "test-model",
                firstMessage,
                TestContext.Current.CancellationToken);

            var duplicate = await service.LearnAsync(
                "local",
                "test-model",
                firstMessage,
                TestContext.Current.CancellationToken);

            const string secondMessage =
                "I upgraded my RAM to 128 GB";

            extractor.Candidate = new MemoryCandidate(
                "computer.ram",
                "128 GB",
                secondMessage);

            var conflict = await service.LearnAsync(
                "local",
                "test-model",
                secondMessage,
                TestContext.Current.CancellationToken);

            var memories = await store.GetAllAsync(
                "local",
                TestContext.Current.CancellationToken);

            Assert.Equal(1, first);
            Assert.Equal(0, duplicate);
            Assert.Equal(0, conflict);

            Assert.Single(memories);

            Assert.Equal(
                "User has 64 GB of RAM.",
                memories[0].Content);
        }
        finally
        {
            File.Delete(databasePath);
            File.Delete($"{databasePath}-wal");
            File.Delete($"{databasePath}-shm");
        }
    }

    private sealed class StubExtractor : IMemoryExtractor
    {
        public MemoryCandidate Candidate { get; set; }
            = new(null, null, null);

        public Task<IReadOnlyList<MemoryCandidate>> ExtractAsync(
            string model,
            string userMessage,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult<
                IReadOnlyList<MemoryCandidate>>(
                    [Candidate]);
        }
    }
}
