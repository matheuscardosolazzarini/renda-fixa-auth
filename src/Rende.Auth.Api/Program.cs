using System.Net;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Rende.Auth.Api.Cookies;
using Rende.Auth.Api.Errors;
using Rende.Auth.Api.Middleware;
using Rende.Auth.Api.RateLimiting;
using Rende.Auth.Api.Startup;
using Rende.Auth.Application;
using Rende.Auth.Application.Common;
using Rende.Auth.Infrastructure;
using Rende.Auth.Infrastructure.Security;

var builder = WebApplication.CreateBuilder(args);

// Primeiro as checagens, que não têm efeito; só depois o que grava: a chave e o usuário de demonstração (RN-18).
StartupSettings settings;
try
{
    settings = StartupSettings.Read(builder.Configuration);
}
catch (InvalidConfigurationException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

// Os corpos válidos, de cadastro, login e troca de senha, ficam muito abaixo disto.
const long maxRequestBodyBytes = 16 * 1024;

builder.Services.AddUrlLogFloor();
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = maxRequestBodyBytes);
builder.Services.Configure<HostFilteringOptions>(options =>
{
    // Sem isso o filtro nativo recusa o Host com uma página HTML em inglês.
    options.IncludeFailureMessage = false;
    // A lista sem os espaços em volta dos nomes, fixada na partida: preenchida, o framework não a relê.
    options.AllowedHosts = settings.AllowedHosts;
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
    // O proxy acrescenta o IP real ao fim do X-Forwarded-For: com limite 1, o que vem à esquerda não forja a origem.
    options.ForwardLimit = 1;
    // As listas são sempre reescritas: o ASPNETCORE_FORWARDEDHEADERS_ENABLED as esvazia, e vazias qualquer um seria
    // um proxy.
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
    if (settings.KnownNetworks.Count == 0)
    {
        options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("127.0.0.0/8"));
        options.KnownProxies.Add(IPAddress.IPv6Loopback);
    }

    foreach (var network in settings.KnownNetworks)
    {
        options.KnownIPNetworks.Add(network);
    }
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // O limite total é global: cobre também uma rota nova, sem exigir atributo na ação.
    options.GlobalLimiter = IpRateLimits.Total(settings.RequestsPerMinute);
    options.OnRejected = IpRateLimits.RejectWith(
        "Foram muitos pedidos em pouco tempo. Espere um minuto e tente de novo.");
    options.AddPolicy(IpRateLimits.LoginPolicy, new IpRateLimitPolicy(
        settings.LoginsPerMinute,
        "Foram muitas tentativas de entrar em pouco tempo. Espere um minuto e tente de novo."));
    options.AddPolicy(IpRateLimits.RegisterPolicy, new IpRateLimitPolicy(
        settings.RegistrationsPerMinute, "Foram muitos cadastros em pouco tempo. Espere um minuto e tente de novo."));
    options.AddPolicy(IpRateLimits.PasswordChangePolicy, new IpRateLimitPolicy(
        settings.PasswordChangesPerMinute,
        "Foram muitas tentativas de trocar a senha em pouco tempo. Espere um minuto e tente de novo."));
});

builder.Services.AddApplication(
    settings.CommonPasswords, settings.RegistrationEnabled, demoAccountEmail: settings.DemoUser?.Email);
builder.Services.AddInfrastructure(settings.ConnectionString);
builder.Services.AddAccessTokens(
    settings.SigningKeyPath, settings.GenerateSigningKeyIfMissing, settings.AccessTokens);
builder.Services.AddSingleton<RefreshTokenCookie>();
builder.Services.AddControllers(options => options.Filters.Add<ErrorDetailLoggingFilter>());
builder.Services.AddHealthChecks();
builder.Services.AddOpenApi();

// O leitor de JSON padrão é trocado por um que recusa o Content-Type que ele não conseguiria ler. Ele fica sem log: as
// mensagens dele repetem pedaços do corpo, que tem a senha (RN-20).
builder.Services.AddOptions<MvcOptions>().Configure<IOptions<JsonOptions>>((options, json) =>
{
    var index = options.InputFormatters.IndexOf(
        options.InputFormatters.OfType<SystemTextJsonInputFormatter>().Single());
    var formatter = new ReadableContentTypeJsonInputFormatter(
        json.Value, NullLogger<SystemTextJsonInputFormatter>.Instance);
    // O OpenAPI anuncia os tipos do leitor. Os outros que ele traz de fábrica as rotas recusam com 415.
    formatter.SupportedMediaTypes.Clear();
    formatter.SupportedMediaTypes.Add("application/json");
    options.InputFormatters[index] = formatter;
});

// Sem isso, os erros que o [ApiController] devolve antes do controller sairiam em ProblemDetails, fora do envelope.
builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    // O 415 passa a sair sem corpo, e o UseStatusCodePages abaixo escreve o envelope.
    options.SuppressMapClientErrors = true;
    options.InvalidModelStateResponseFactory = InvalidModelStateResponse.Create;
});

// O descarte esvazia o log também quando a partida é recusada.
await using var app = builder.Build();

try
{
    app.Services.LoadSigningKey();
}
catch (SigningKeyException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

// Antes de aceitar pedidos: o hash que iguala o tempo do login de conta inexistente (RN-04).
app.Services.CreateDummyPasswordHash();

// Antes de aceitar pedidos: o /health só responde com a partida terminada.
if (settings.DemoUser is { } demoUser && !await app.TryCreateDemoUserAsync(demoUser))
{
    return 1;
}

// Primeiro: o limite de pedidos usa o IP real de quem chamou. Sem UseHttpsRedirection: o TLS termina no proxy, e
// redirecionar um POST já teria mandado a senha em claro.
app.UseForwardedHeaders();
app.UseMiddleware<NoStoreMiddleware>();
app.UseMiddleware<ExceptionHandlingMiddleware>();

// 404 de rota que não existe, 405 e 415 saem do framework sem corpo. Só respostas vazias passam por aqui.
app.UseStatusCodePages(async statusCodeContext =>
{
    var response = statusCodeContext.HttpContext.Response;

    await response.WriteAsJsonAsync(
        ApiResponse<object>.Error(response.StatusCode, StatusCodeMessage.For(response.StatusCode)));
});

app.UseRateLimiter();
app.MapControllers();

// O documento OpenAPI só em Development: fora dele a rota não existe e dá 404 no envelope.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// Só diz que o processo responde, sem checagem registrada e sem consultar o banco. Restrito a GET e HEAD: sem isso o
// MapHealthChecks aceita qualquer verbo.
app.MapHealthChecks("/health")
    .WithMetadata(new HttpMethodMetadata(["GET", "HEAD"]))
    .DisableRateLimiting();

await app.RunAsync();

return 0;

// Expõe o tipo de entrada da Api aos testes de arquitetura e ao WebApplicationFactory.
public partial class Program;
