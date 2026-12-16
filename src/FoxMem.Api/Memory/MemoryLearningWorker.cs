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
            _logger.LogInformation(
                "Automatic memory learning is disabled.");

            return;
        }

        _logger.LogInformation(
            "Automatic memory learning is enabled.");

        await foreach (var job in _queue.ReadAllAsync(
                           stoppingToken))
        {
            try
            {
                await using var scope =
                    _scopeFactory.CreateAsyncScope();

                var learningService = scope.ServiceProvider
                    .GetRequiredService<MemoryCandidateLearningService>();

                using var timeout =
                    CancellationTokenSource
                        .CreateLinkedTokenSource(
                            stoppingToken);

                timeout.CancelAfter(
                    TimeSpan.FromMinutes(2));

                _logger.LogInformation(
                    "Processing memory learning job using {ServiceType}.",
                    learningService.GetType().Name);

                var savedCount =
                    await learningService.LearnAsync(
                        job.UserId,
                        job.Model,
                        job.UserMessage,
                        timeout.Token);

                _logger.LogInformation(
                    "Memory learning completed. Saved {Count} memories.",
                    savedCount);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning(
                    "Memory learning timed out.");
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    "Memory learning failed: {ExceptionType}",
                    exception.GetType().Name);
            }
        }
    }
}
