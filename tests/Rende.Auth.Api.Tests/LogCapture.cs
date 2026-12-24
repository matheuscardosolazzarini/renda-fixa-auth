using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Rende.Auth.Api.Tests;

// Guarda tudo o que um provedor de log recebe: a mensagem, os valores estruturados, os escopos e a exceção. O que o
// serviço corta antes, abaixo de Warning nas categorias que escrevem a URL (RN-20), não chega aqui.
public sealed class LogCapture : ILoggerProvider
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();

    public IReadOnlyList<LogEntry> Entries => [.. _entries];

    public ILogger CreateLogger(string categoryName) => new CaptureLogger(categoryName, _entries);

    public void Dispose()
    {
    }

    private static string Describe(object? state)
    {
        var text = new StringBuilder().Append(state);

        if (state is IEnumerable<KeyValuePair<string, object?>> values)
        {
            foreach (var (key, value) in values)
            {
                text.Append(' ').Append(key).Append('=').Append(value);
            }
        }

        return text.ToString();
    }

    private sealed class CaptureLogger(string category, ConcurrentQueue<LogEntry> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            entries.Enqueue(new LogEntry(category, LogLevel.None, string.Empty, Describe(state)));
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, exception);
            entries.Enqueue(new LogEntry(category, logLevel, message, $"{message} {Describe(state)} {exception}"));
        }
    }
}

public sealed record LogEntry(string Category, LogLevel Level, string Message, string Everything);
