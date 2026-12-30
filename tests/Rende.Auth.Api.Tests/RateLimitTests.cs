using System.Net.Http.Json;
using System.Text;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-14. O fim da janela não é testado: o limitador do ASP.NET Core lê o relógio do sistema, sem TimeProvider, e
// nenhum teste espera o relógio. O Retry-After de 60 segundos é o tamanho da janela configurada.
public sealed class RateLimitTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    private const string LoginLimitKey = "RateLimiting:LoginsPerMinute";
    private const string RegistrationLimitKey = "RateLimiting:RegistrationsPerMinute";
    private const string RequestLimitKey = "RateLimiting:RequestsPerMinute";

    private const string LoginLimitMessage =
        "Foram muitas tentativas de entrar em pouco tempo. Espere um minuto e tente de novo.";

    private const string RegistrationLimitMessage =
        "Foram muitos cadastros em pouco tempo. Espere um minuto e tente de novo.";

    private const string RequestLimitMessage =
        "Foram muitos pedidos em pouco tempo. Espere um minuto e tente de novo.";

    private const string PasswordChangeLimitMessage =
        "Foram muitas tentativas de trocar a senha em pouco tempo. Espere um minuto e tente de novo.";

    private const string Jwks = "/.well-known/jwks.json";

    [Fact]
    public async Task O_decimo_primeiro_login_do_minuto_responde_429_com_o_texto_do_login()
    {
        // Arrange
        var accepted = new List<int>();
        for (var attempt = 0; attempt < 10; attempt++)
        {
            accepted.Add((int)(await LoginAsync("ninguem@example.com")).StatusCode);
        }

        // Act
        var rejected = await LoginAsync("ninguem@example.com");

        // Assert
        Assert.All(accepted, status => Assert.Equal(401, status));
        await AssertRateLimitedAsync(rejected, LoginLimitMessage);
        AssertNoStore(rejected);
    }

    [Fact]
    public async Task O_sexto_cadastro_do_minuto_responde_429_com_o_texto_do_cadastro_e_nao_cria_conta()
    {
        // Arrange
        var accepted = new List<int>();
        for (var index = 0; index < 5; index++)
        {
            accepted.Add((int)(await RegisterAsync($"pessoa{index}@example.com")).StatusCode);
        }

        // Act
        var rejected = await RegisterAsync("sexta@example.com");

        // Assert
        Assert.All(accepted, status => Assert.Equal(201, status));
        await AssertRateLimitedAsync(rejected, RegistrationLimitMessage);
        AssertNoStore(rejected);
        Assert.Empty(SetCookies(rejected));
        Assert.Equal(5, await CountAccountsAsync());
    }

    [Fact]
    public async Task O_pedido_121_do_minuto_responde_429_com_o_texto_do_total_em_qualquer_rota()
    {
        // Arrange
        var accepted = new List<int>();
        for (var index = 0; index < 120; index++)
        {
            accepted.Add((int)(await Client.GetAsync(Jwks, CancellationToken)).StatusCode);
        }

        // Act
        var rejected = await Client.GetAsync(Jwks, CancellationToken);
        var login = await LoginAsync();
        var register = await RegisterAsync();
        var refresh = await RefreshAsync(null);
        var logout = await LogoutAsync(null);

        // Assert
        Assert.All(accepted, status => Assert.Equal(200, status));
        foreach (var response in new[] { rejected, login, register, refresh, logout })
        {
            await AssertRateLimitedAsync(response, RequestLimitMessage);
        }

        Assert.Equal(0, await CountAccountsAsync());
        // O 429 da renovação não apaga o cookie: a sessão continua.
        Assert.Empty(SetCookies(refresh));
        Assert.Empty(SetCookies(logout));
    }

    // Com os limites padrão: o pedido recusado pelo tipo de corpo gasta a vaga da rota como qualquer outro.
    [Theory]
    [InlineData("/api/auth/change-password", 5, PasswordChangeLimitMessage)]
    [InlineData("/api/auth/login", 10, LoginLimitMessage)]
    [InlineData("/api/auth/register", 5, RegistrationLimitMessage)]
    public async Task Corpo_que_nao_e_json_conta_no_limite_da_rota(string path, int limit, string message)
    {
        // Arrange
        var accepted = new List<int>();
        for (var index = 0; index < limit; index++)
        {
            var contentType = index % 2 == 0 ? "text/plain" : "application/x-www-form-urlencoded";
            var content = new StringContent("oi", Encoding.UTF8, contentType);
            accepted.Add((int)(await SendAsync(HttpMethod.Post, path, content)).StatusCode);
        }

        // Act
        var rejected = await SendAsync(HttpMethod.Post, path, new StringContent("oi", Encoding.UTF8, "text/plain"));

        // Assert
        Assert.All(accepted, status => Assert.Equal(415, status));
        await AssertRateLimitedAsync(rejected, message);
        AssertNoStore(rejected);
        Assert.Empty(SetCookies(rejected));
    }

    [Theory]
    [InlineData(LoginLimitKey, "/api/auth/login", LoginLimitMessage)]
    [InlineData(RegistrationLimitKey, "/api/auth/register", RegistrationLimitMessage)]
    [InlineData(RequestLimitKey, "/api/auth/refresh", RequestLimitMessage)]
    public async Task Limite_configurado_vale_no_lugar_do_padrao(string key, string path, string message)
    {
        // Arrange
        Settings[key] = "2";
        var first = await PostInvalidAsync(path);
        var second = await PostInvalidAsync(path);

        // Act
        var third = await PostInvalidAsync(path);

        // Assert
        Assert.NotEqual(429, (int)first.StatusCode);
        Assert.NotEqual(429, (int)second.StatusCode);
        await AssertRateLimitedAsync(third, message);
    }

    [Theory]
    [InlineData("/API/AUTH/LOGIN", LoginLimitKey, LoginLimitMessage)]
    [InlineData("/api/auth/login/", LoginLimitKey, LoginLimitMessage)]
    [InlineData("/api/auth/%6Cogin?register=1", LoginLimitKey, LoginLimitMessage)]
    [InlineData("/API/Auth/Register/", RegistrationLimitKey, RegistrationLimitMessage)]
    public async Task O_texto_do_429_vem_da_acao_e_nao_do_caminho_escrito(string path, string key, string message)
    {
        // Arrange
        Settings[key] = "1";
        var canonical = key == RegistrationLimitKey ? "/api/auth/register" : "/api/auth/login";
        await PostInvalidAsync(canonical);

        // Act
        var response = await PostInvalidAsync(path);

        // Assert
        await AssertRateLimitedAsync(response, message);
    }

    [Fact]
    public async Task O_limite_de_uma_acao_nao_vale_para_a_outra()
    {
        // Arrange
        Settings[LoginLimitKey] = "1";
        Settings[RegistrationLimitKey] = "1";
        await LoginAsync("sem-arroba");
        Assert.Equal(429, (int)(await LoginAsync("sem-arroba")).StatusCode);

        // Act
        var register = await RegisterAsync();
        var refresh = await RefreshAsync(null);

        // Assert
        Assert.Equal(201, (int)register.StatusCode);
        Assert.Equal(401, (int)refresh.StatusCode);
    }

    // O middleware tenta duas vezes quando a política da ação recusa: o total não pode ser gasto em dobro.
    [Fact]
    public async Task Pedido_recusado_pelo_limite_da_acao_conta_uma_vez_so_no_total()
    {
        // Arrange
        Settings[LoginLimitKey] = "1";
        Settings[RequestLimitKey] = "5";
        var logins = new List<HttpResponseMessage>();
        for (var index = 0; index < 4; index++)
        {
            logins.Add(await LoginAsync("sem-arroba"));
        }

        // Act
        var fifth = await Client.GetAsync(Jwks, CancellationToken);
        var sixth = await Client.GetAsync(Jwks, CancellationToken);

        // Assert
        Assert.Equal([400, 429, 429, 429], logins.Select(response => (int)response.StatusCode));
        foreach (var response in logins.Skip(1))
        {
            await AssertRateLimitedAsync(response, LoginLimitMessage);
        }

        Assert.Equal(200, (int)fifth.StatusCode);
        await AssertRateLimitedAsync(sixth, RequestLimitMessage);
    }

    [Fact]
    public async Task Login_recusado_pelo_limite_nao_conta_erro_de_senha_nem_bloqueia()
    {
        // Arrange
        Settings[LoginLimitKey] = "2";
        var id = await CreateAccountAsync();
        var statuses = new List<int>();

        // Act
        for (var attempt = 0; attempt < 8; attempt++)
        {
            statuses.Add((int)(await LoginAsync(password: WrongPassword)).StatusCode);
        }

        // Assert
        Assert.Equal([401, 401, 429, 429, 429, 429, 429, 429], statuses);
        var user = await UseDatabaseAsync(context => context.Users.FindAsync([id], CancellationToken).AsTask());
        Assert.Equal(2, user!.AccessFailedCount);
        Assert.Null(user.LockoutEnd);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    public async Task Health_nunca_e_limitado_nem_gasta_o_total(string method)
    {
        // Arrange
        Settings[RequestLimitKey] = "1";
        var health = new List<int>();

        // Act
        for (var index = 0; index < 5; index++)
        {
            health.Add((int)(await SendAsync(new HttpMethod(method), "/health")).StatusCode);
        }

        var first = await Client.GetAsync(Jwks, CancellationToken);
        var second = await Client.GetAsync(Jwks, CancellationToken);
        var healthAfterLimit = await SendAsync(new HttpMethod(method), "/health");

        // Assert
        Assert.All(health, status => Assert.Equal(200, status));
        Assert.Equal(200, (int)first.StatusCode);
        Assert.Equal(429, (int)second.StatusCode);
        Assert.Equal(200, (int)healthAfterLimit.StatusCode);
    }

    // E-mail malformado: o pedido passa pelo limite e é recusado sem o custo do hash.
    private Task<HttpResponseMessage> PostInvalidAsync(string path) =>
        SendAsync(HttpMethod.Post, path, JsonContent.Create(new { email = "sem-arroba", password = Password }));

    private static async Task AssertRateLimitedAsync(HttpResponseMessage response, string message)
    {
        await AssertRefusalAsync(response, 429, message);
        Assert.Equal("60", Assert.Single(response.Headers.GetValues("Retry-After")));
    }

    private static void AssertNoStore(HttpResponseMessage response) =>
        Assert.Equal("no-store", Assert.Single(response.Headers.GetValues("Cache-Control")));
}
