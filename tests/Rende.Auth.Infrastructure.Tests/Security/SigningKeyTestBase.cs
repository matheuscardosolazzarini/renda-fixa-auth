using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rende.Auth.Application.Tokens;
using Rende.Auth.Infrastructure.Security;

namespace Rende.Auth.Infrastructure.Tests.Security;

// Cada teste tem a própria pasta temporária, apagada no fim. As chaves são criadas na hora e nunca vão para o
// repositório.
public abstract class SigningKeyTestBase : IDisposable
{
    protected const string Issuer = "rende-auth";
    protected const string Audience = "rende-api";

    private readonly List<ServiceProvider> _providers = [];

    protected SigningKeyTestBase()
    {
        Folder = Directory.CreateTempSubdirectory("rende-auth-key-").FullName;
        KeyPath = Path.Combine(Folder, "signing.pem");
    }

    protected string Folder { get; }

    protected string KeyPath { get; }

    private protected LoggerProviderStub Logs { get; } = new();

    public void Dispose()
    {
        foreach (var provider in _providers)
        {
            provider.Dispose();
        }

        Directory.Delete(Folder, recursive: true);

        GC.SuppressFinalize(this);
    }

    protected ServiceProvider BuildProvider(
        string? path = null,
        bool generate = false,
        TimeProvider? clock = null,
        string issuer = Issuer,
        string audience = Audience)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(Logs));

        if (clock is not null)
        {
            services.AddSingleton(clock);
        }

        services.AddAccessTokens(path ?? KeyPath, generate, new AccessTokenOptions(issuer, audience));

        var provider = services.BuildServiceProvider();
        lock (_providers)
        {
            _providers.Add(provider);
        }

        return provider;
    }

    protected IPublicKeySource Load(string? path = null, bool generate = false) =>
        BuildProvider(path, generate).GetRequiredService<IPublicKeySource>();

    protected static string NewPrivateKeyPem(ECCurve? curve = null)
    {
        using var key = ECDsa.Create(curve ?? ECCurve.NamedCurves.nistP256);
        return key.ExportPkcs8PrivateKeyPem();
    }

    // A chave recém-gravada, só para o dono: fora do Windows, o arquivo que outros leem gera aviso.
    protected string WriteKeyFile(string content, string? path = null)
    {
        path ??= KeyPath;
        File.WriteAllText(path, content);

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return path;
    }

    protected string[] FilesInFolder() =>
        [.. Directory.EnumerateFileSystemEntries(Folder).Select(entry => Path.GetFileName(entry)!)];

    private protected sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

    private protected sealed class LoggerProviderStub : ILoggerProvider
    {
        private readonly ConcurrentQueue<LogEntry> _entries = new();

        public IReadOnlyList<LogEntry> Entries => [.. _entries];

        public ILogger CreateLogger(string categoryName) => new Logger(_entries);

        public void Dispose()
        {
        }

        private sealed class Logger(ConcurrentQueue<LogEntry> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter) =>
                entries.Enqueue(new LogEntry(logLevel, formatter(state, exception), exception));
        }
    }
}
