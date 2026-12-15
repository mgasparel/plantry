using Microsoft.Extensions.Logging;

namespace Plantry.Tests.Integration.Infrastructure;

internal sealed class RecordingLogger<T> : ILogger<T>
{
    public List<string> SuccessMessages { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel level) => true;
    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (level == LogLevel.Information)
            SuccessMessages.Add(formatter(state, exception));
    }
}
