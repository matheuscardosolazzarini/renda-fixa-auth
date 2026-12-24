using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Rende.Auth.Api.Tests;

// O serviço em memória. Cada teste diz a configuração e o relógio. Só a configuração informada vale por cima do
// appsettings.json: o que o teste não informa fica no padrão do serviço.
public sealed class AuthApiFactory : WebApplicationFactory<Program>
{
    private readonly IReadOnlyDictionary<string, string> _settings;
    private readonly TimeProvider _timeProvider;
    private readonly Action<IServiceCollection> _configureServices;
    private readonly LogCapture _logs;
    private readonly string _environment;

    public AuthApiFactory(
        IReadOnlyDictionary<string, string> settings,
        TimeProvider timeProvider,
        LogCapture logs,
        Action<IServiceCollection> configureServices,
        string environment)
    {
        _settings = settings;
        _timeProvider = timeProvider;
        _logs = logs;
        _configureServices = configureServices;
        _environment = environment;

        // Em https: com http, o cliente de teste não devolve um cookie Secure.
        ClientOptions.BaseAddress = new Uri("https://localhost");
        // O teste escreve o cabeçalho Cookie, para escolher qual token apresenta.
        ClientOptions.HandleCookies = false;
        ClientOptions.AllowAutoRedirect = false;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment);

        foreach (var (key, value) in _settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureLogging(logging =>
        {
            logging.ClearProviders();
            logging.AddProvider(_logs);
            logging.AddFilter<LogCapture>(null, LogLevel.Trace);
            logging.SetMinimumLevel(LogLevel.Trace);
        });

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(_timeProvider);
            _configureServices(services);
        });
    }
}
