using FoxMem.Application.Memory;

namespace FoxMem.Api.BackgroundServices;

public sealed class MemoryLearningWorker : BackgroundService
{
    private readonly MemoryLearningQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MemoryLearningWorker> _logger;

    public MemoryLearningWorker(
        MemoryLearningQueue queue,
        IServiceScopeFactory scopeFactory,
        ILogger<MemoryLearningWorker> logger)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_queue.Enabled)
        {
            _logger.LogInformation("Automatic memory learning is disabled.");

            return;
        }

        _logger.LogInformation("Automatic memory learning is enabled.");

        await foreach (var job in _queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();

                var service = scope.ServiceProvider.GetRequiredService<MemoryCandidateLearningService>();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, job.Discarded);
                timeout.CancelAfter(TimeSpan.FromMinutes(2));

                var candidates = await service.ProposeAsync(job.UserId, job.Model, job.UserMessage, timeout.Token);
                _logger.LogInformation("Saved {Count} memory candidates for review.", candidates.Count);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
                when (job.Discarded.IsCancellationRequested)
            {
                _logger.LogInformation("Skipped memory learning from before a restore.");
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("Memory learning timed out.");
            }
            catch (Exception exception)
            {
                _logger.LogWarning("Memory learning failed: {ExceptionType}", exception.GetType().Name);
            }
        }
    }
}
