using FoxMem.Application.Memory;

namespace FoxMem.Api.BackgroundServices;

public sealed class MemoryEmbeddingWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MemoryEmbeddingWorker> _logger;

    public MemoryEmbeddingWorker(IServiceScopeFactory scopeFactory, ILogger<MemoryEmbeddingWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Automatic embedding indexing is enabled.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope =
                    _scopeFactory.CreateAsyncScope();

                var indexer = scope.ServiceProvider
                    .GetRequiredService<MemoryEmbeddingIndexer>();

                var result = await indexer.IndexAsync(
                    "local",
                    stoppingToken);

                if (result.Indexed > 0 ||
                    result.Rejected > 0)
                {
                    _logger.LogInformation(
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
                _logger.LogWarning(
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
