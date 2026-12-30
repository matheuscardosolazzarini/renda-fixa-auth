using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Domain.Entities;
using Rende.Auth.Infrastructure.Identity;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// Um banco e uma chave de assinatura por teste. O serviço só sobe no primeiro uso, e até ali o teste ainda muda a
// configuração.
public abstract class ApiTestBase : IDisposable
{
    protected const string CookieName = "__Secure-rende-refresh";
    protected const string Email = "Pessoa@Example.com";
    protected const string Password = "cavalo bateria grampo azul";
    protected const string WrongPassword = "outra senha bem comprida";
    protected const string NewPassword = "tigela janela moeda verde";
    protected const string RegistrationKey = "Registration:Enabled";
    protected const string PasswordChangeLimitKey = "RateLimiting:PasswordChangesPerMinute";

    protected const string EndedMessage = "Sua sessão terminou. Entre de novo.";
    protected const string JustExchangedMessage = "Sua sessão acabou de ser renovada em outra aba. Tente de novo.";
    protected const string WrongCurrentMessage =
        "A senha atual está incorreta. Depois de várias tentativas seguidas, a troca fica pausada por alguns minutos.";
    protected const string PausedMessage =
        "A troca de senha está pausada, porque a senha atual foi informada errada várias vezes. "
        + "Espere alguns minutos e tente de novo.";
    protected const string RefusedMessage =
        "E-mail ou senha incorretos. Depois de várias tentativas seguidas, a entrada fica bloqueada por alguns minutos.";

    protected static readonly DateTimeOffset Start = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);

    // "Um instante" é a precisão do PostgreSQL.
    protected static readonly TimeSpan Instant = TimeSpan.FromMicroseconds(1);

    private readonly PostgreSqlFixture _postgres;
    private readonly string _connectionString;
    private readonly string _keyFolder = Directory.CreateTempSubdirectory("rende-auth-api-").FullName;
    private readonly TimeProviderStub _clock = new(Start);
    private readonly List<AuthApiFactory> _factories = [];
    private AuthApiFactory? _factory;
    private HttpClient? _client;

    protected ApiTestBase(PostgreSqlFixture postgres)
    {
        _postgres = postgres;
        _connectionString = postgres.CreateDatabase();

        SigningKeyPath = Path.Combine(_keyFolder, "signing.pem");
        using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            File.WriteAllText(SigningKeyPath, key.ExportPkcs8PrivateKeyPem());
        }

        Settings = new Dictionary<string, string>
        {
            ["ConnectionStrings:DefaultConnection"] = _connectionString,
            ["SigningKey:Path"] = SigningKeyPath,
            [RegistrationKey] = "true",
        };
    }

    protected static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    protected Dictionary<string, string> Settings { get; }

    protected string SigningKeyPath { get; }

    protected string ConnectionString => _connectionString;

    protected LogCapture Logs { get; } = new();

    protected DateTimeOffset Now
    {
        get => _clock.Now;
        set => _clock.Now = value;
    }

    protected AuthApiFactory Factory => _factory ??= NewFactory();

    protected HttpClient Client => _client ??= Factory.CreateClient();

    // O ambiente em que o serviço roda de verdade, salvo quando o teste pede outro.
    protected string EnvironmentName { get; set; } = "Production";

    // Para o teste que precisa trocar um serviço, como o que provoca uma exceção.
    protected Action<IServiceCollection> ConfigureServices { get; set; } = _ => { };

    // Outra instância do serviço, com a mesma configuração e o mesmo banco: serve para simular o reinício.
    protected AuthApiFactory NewFactory()
    {
        var factory = new AuthApiFactory(Settings, _clock, Logs, ConfigureServices, EnvironmentName);
        _factories.Add(factory);
        return factory;
    }

    protected async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, HttpContent? content = null, string? token = null,
        params string[] fetchSite)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };

        if (token is not null)
        {
            request.Headers.Add("Cookie", $"{CookieName}={token}");
        }

        if (fetchSite.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", fetchSite);
        }

        return await Client.SendAsync(request, CancellationToken);
    }

    protected Task<HttpResponseMessage> RegisterAsync(
        string? email = Email, string? password = Password, string? token = null) =>
        SendAsync(HttpMethod.Post, "/api/auth/register", JsonContent.Create(new { email, password }), token);

    protected Task<HttpResponseMessage> LoginAsync(
        string? email = Email, string? password = Password, string? token = null) =>
        SendAsync(HttpMethod.Post, "/api/auth/login", JsonContent.Create(new { email, password }), token);

    protected Task<HttpResponseMessage> RefreshAsync(string? token) =>
        SendAsync(HttpMethod.Post, "/api/auth/refresh", token: token);

    protected Task<HttpResponseMessage> LogoutAsync(string? token) =>
        SendAsync(HttpMethod.Post, "/api/auth/logout", token: token);

    protected Task<HttpResponseMessage> ChangePasswordAsync(
        string? token, string? currentPassword = Password, string? newPassword = NewPassword) =>
        SendAsync(
            HttpMethod.Post, "/api/auth/change-password", JsonContent.Create(new { currentPassword, newPassword }),
            token);

    protected Task<HttpResponseMessage> LogoutAllAsync(string? token) =>
        SendAsync(HttpMethod.Post, "/api/auth/logout-all", token: token);

    // Cadastra e devolve o token de renovação que veio no cookie.
    protected async Task<string> OpenSessionAsync()
    {
        var response = await RegisterAsync();
        Assert.Equal(201, (int)response.StatusCode);

        return TokenFrom(response);
    }

    protected static IReadOnlyList<string> SetCookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values) ? [.. values] : [];

    // O valor do cookie de renovação, do cabeçalho cru.
    protected static string TokenFrom(HttpResponseMessage response)
    {
        var header = Assert.Single(SetCookies(response));
        var pair = header.Split("; ")[0];
        Assert.StartsWith($"{CookieName}=", pair);

        var token = pair[(CookieName.Length + 1)..];
        Assert.NotEmpty(token);

        return token;
    }

    // Apagado com os mesmos atributos de quando foi criado (RN-12).
    protected static void AssertCookieDeleted(HttpResponseMessage response)
    {
        var parts = Assert.Single(SetCookies(response)).Split("; ");
        Assert.Equal($"{CookieName}=", parts[0]);
        Assert.Equal(
            ["expires=Thu, 01 Jan 1970 00:00:00 GMT", "httponly", "path=/api/auth", "samesite=strict", "secure"],
            parts.Skip(1).Order(StringComparer.Ordinal));
    }

    protected static string Header(HttpResponseMessage response, string name) =>
        Assert.Single(response.Headers.GetValues(name));

    protected static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(CancellationToken));
        return document.RootElement.Clone();
    }

    protected static string[] PropertyNames(JsonElement element) =>
        [.. element.EnumerateObject().Select(property => property.Name)];

    // O envelope de uma recusa (RN-15), com o texto e os campos.
    protected static async Task AssertRefusalAsync(
        HttpResponseMessage response, int statusCode, string message, params string[] fields)
    {
        Assert.Equal(statusCode, (int)response.StatusCode);
        var body = await ReadJsonAsync(response);
        Assert.Equal(["statusCode", "success", "message", "data", "fields"], PropertyNames(body));
        Assert.Equal(statusCode, body.GetProperty("statusCode").GetInt32());
        Assert.False(body.GetProperty("success").GetBoolean());
        Assert.Equal(message, body.GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("data").ValueKind);
        Assert.Equal(fields, body.GetProperty("fields").EnumerateArray().Select(field => field.GetString()));
    }

    protected async Task<T> UseDatabaseAsync<T>(Func<AuthDbContext, Task<T>> query)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<AuthDbContext>());
    }

    // Grava a conta sem passar pelas regras do cadastro nem abrir sessão.
    protected async Task<Guid> CreateAccountAsync(string email = Email, string password = Password)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        Assert.True(EmailAddress.TryCreate(email, out var address));
        var account = await scope.ServiceProvider.GetRequiredService<IAccountService>()
            .CreateAsync(address, password);

        return Assert.IsType<Account>(account).Id;
    }

    protected Task<int> CountAccountsAsync() =>
        UseDatabaseAsync(context => context.Users.CountAsync(CancellationToken));

    // Da mais antiga para a mais nova.
    protected Task<List<Session>> ReadSessionsAsync() =>
        UseDatabaseAsync(context => context.Sessions.Include(session => session.Tokens)
            .OrderBy(session => session.StartedAt).ToListAsync(CancellationToken));

    public virtual void Dispose()
    {
        _client?.Dispose();

        foreach (var factory in _factories)
        {
            factory.Dispose();
        }

        _postgres.DropDatabase(_connectionString);
        Directory.Delete(_keyFolder, recursive: true);

        GC.SuppressFinalize(this);
    }

    private sealed class TimeProviderStub(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
