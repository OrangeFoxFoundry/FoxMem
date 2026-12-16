using Engram.Application.Memory;

namespace Engram.Api.BackgroundServices;

public sealed class MemoryLearningWorker(
    MemoryLearningQueue queue,
    IServiceScopeFactory scopeFactory,
    ILogger<MemoryLearningWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        if (!queue.Enabled)
        {
            logger.LogInformation(
                "Automatic memory learning is disabled.");

            return;
        }

        logger.LogInformation(
            "Automatic memory learning is enabled.");

        await foreach (var job in queue.ReadAllAsync(
                           stoppingToken))
        {
            try
            {
                await using var scope =
                    scopeFactory.CreateAsyncScope();

                var learningService = scope.ServiceProvider
                    .GetRequiredService<MemoryCandidateLearningService>();

                using var timeout =
                    CancellationTokenSource
                        .CreateLinkedTokenSource(
                            stoppingToken);

                timeout.CancelAfter(
                    TimeSpan.FromMinutes(2));

                logger.LogInformation(
                    "Processing memory learning job using {ServiceType}.",
                    learningService.GetType().Name);

                var savedCount =
                    await learningService.LearnAsync(
                        job.UserId,
                        job.Model,
                        job.UserMessage,
                        timeout.Token);

                logger.LogInformation(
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
                logger.LogWarning(
                    "Memory learning timed out.");
            }
            catch (Exception exception)
            {
                logger.LogWarning(
                    "Memory learning failed: {ExceptionType}",
                    exception.GetType().Name);
            }
        }
    }
}