using System.Threading.Channels;

namespace Engram.Api.BackgroundServices;

public sealed record MemoryLearningJob(
    string UserId,
    string Model,
    string UserMessage);

public sealed class MemoryLearningQueue(IConfiguration configuration)
{
    private readonly Channel<MemoryLearningJob> _channel =
        Channel.CreateBounded<MemoryLearningJob>(
            new BoundedChannelOptions(32)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait
            });

    public bool Enabled { get; } =
        configuration.GetValue<bool>(
            "Engram:Learning:Enabled");

    public bool TryEnqueue(MemoryLearningJob job)
    {
        if (!Enabled ||
            string.IsNullOrWhiteSpace(job.UserMessage) ||
            job.UserMessage.Length > 4000)
        {
            return false;
        }

        return _channel.Writer.TryWrite(job);
    }

    public IAsyncEnumerable<MemoryLearningJob> ReadAllAsync(
        CancellationToken cancellationToken = default)
    {
        return _channel.Reader.ReadAllAsync(
            cancellationToken);
    }
}