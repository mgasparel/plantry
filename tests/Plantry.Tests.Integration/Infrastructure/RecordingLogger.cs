using Microsoft.Extensions.Logging;

namespace Plantry.Tests.Integration.Infrastructure;

internal sealed class RecordingLogger<T> : ILogger<T>
{
    public List<string> SuccessMessages { get; } = [];
    public List<string> Warnings { get; } = [];
    public List<(string Message, Exception? Exception)> Errors { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel level) => true;
    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (level == LogLevel.Error)
            Errors.Add((formatter(state, exception), exception));
        if (level == LogLevel.Warning)
            Warnings.Add(formatter(state, exception));
        if (level == LogLevel.Information)
            SuccessMessages.Add(formatter(state, exception));
    }
}
