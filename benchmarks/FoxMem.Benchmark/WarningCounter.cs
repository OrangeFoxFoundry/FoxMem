using Microsoft.Extensions.Logging;

namespace FoxMem.Benchmark;

/// <summary>
/// Counts logged warnings. FoxMem carries on without memories when reranking or embedding fails, which would
/// otherwise look like a correct answer to a question that has no matching memory.
/// </summary>
internal sealed class WarningCounter : ILoggerProvider, ILogger
{
    public int Count { get; private set; }

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (IsEnabled(logLevel))
        {
            Count++;
            Console.WriteLine($"  Warning: {formatter(state, exception)}");
        }
    }

    public void Dispose()
    {
    }
}
