using Engram.Application.Memory;

namespace Engram.Api.BackgroundServices;

public sealed class MemoryEmbeddingWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<MemoryEmbeddingWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        logger.LogInformation(
            "Automatic embedding indexing is enabled.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope =
                    scopeFactory.CreateAsyncScope();

                var indexer = scope.ServiceProvider
                    .GetRequiredService<MemoryEmbeddingIndexer>();

                var result = await indexer.IndexAsync(
                    "local",
                    stoppingToken);

                if (result.Indexed > 0 ||
                    result.Rejected > 0)
                {
                    logger.LogInformation(
                        "Embedding indexing completed. " +
                        "Indexed {Indexed}, rejected {Rejected}.",
                        result.Indexed,
                        result.Rejected);
                }
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(
                    "Embedding indexing failed: {ExceptionType}",
                    exception.GetType().Name);
            }

            try
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(15),
                    stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}