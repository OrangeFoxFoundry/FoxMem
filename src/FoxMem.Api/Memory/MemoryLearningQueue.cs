using System.Threading.Channels;

namespace FoxMem.Api.BackgroundServices;

public sealed record MemoryLearningJob(string UserId, string Model, string UserMessage)
{
    /// <summary>Cancelled when a restore replaces the chat that this job came from.</summary>
    public CancellationToken Discarded { get; init; }
}

public sealed class MemoryLearningQueue
{
    private readonly Channel<MemoryLearningJob> _channel =
        Channel.CreateBounded<MemoryLearningJob>(
            new BoundedChannelOptions(32)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait
            });

    private CancellationTokenSource _discard = new();

    public bool Enabled { get; }

    public MemoryLearningQueue(IConfiguration configuration)
    {
        Enabled = configuration.GetValue<bool>("FoxMem:Learning:Enabled");
    }

    public bool TryEnqueue(MemoryLearningJob job)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(job.UserMessage) || job.UserMessage.Length > 4000)
        {
            return false;
        }

        return _channel.Writer.TryWrite(job with { Discarded = _discard.Token });
    }

    /// <summary>Drops the jobs that are waiting or running, so that they do not add to restored data.</summary>
    public void DiscardJobs()
    {
        Interlocked.Exchange(ref _discard, new CancellationTokenSource()).Cancel();
    }

    public IAsyncEnumerable<MemoryLearningJob> ReadAllAsync(CancellationToken cancellationToken = default)
    {
        return _channel.Reader.ReadAllAsync(cancellationToken);
    }
}
