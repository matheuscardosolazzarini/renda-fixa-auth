using System.Net.Http.Json;
using System.Text;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-13, RN-14 e RN-15 nas rotas de troca de senha e de saída de todos.
public sealed class AccountRouteSurfaceTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    private const string OtherSiteMessage = "Este pedido só pode ser feito pelo próprio Rende.";
    private const string ChangeLimitMessage =
        "Foram muitas tentativas de trocar a senha em pouco tempo. Espere um minuto e tente de novo.";
    private const string RequestLimitMessage =
        "Foram muitos pedidos em pouco tempo. Espere um minuto e tente de novo.";

    public static TheoryData<string, string[]> OtherSiteRequests()
    {
        var data = new TheoryData<string, string[]>();
        string[][] values =
        [
            ["cross-site"],
            ["same-site"],
            ["Cross-Site"],
            ["SAME-SITE"],
            ["same-origin", "cross-site"],
            ["none, same-site"],
        ];

        foreach (var action in new[] { "change-password", "logout-all" })
        {
            foreach (var value in values)
            {
                data.Add(action, value);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(OtherSiteRequests))]
    public async Task Pedido_de_outro_site_responde_403_sem_mudar_nada(string action, string[] fetchSite)
    {
        // Arrange
        var token = await OpenSessionAsync();

        // Act
        var response = await PostAsync(action, token, fetchSite);

        // Assert
        await AssertRefusalAsync(response, 403, OtherSiteMessage);
        Assert.Empty(SetCookies(response));
        Assert.Equal("no-store", Header(response, "Cache-Control"));
        var session = Assert.Single(await ReadSessionsAsync());
        Assert.Null(session.RevokedAt);
        Assert.Null(Assert.Single(session.Tokens).ExchangedAt);
        Assert.Equal(200, (int)(await LoginAsync()).StatusCode);
    }

    // O tipo de corpo que um site alheio consegue enviar: a origem é recusada antes do tipo.
    [Theory]
    [InlineData("cross-site", "text/plain")]
    [InlineData("cross-site", "application/x-www-form-urlencoded")]
    [InlineData("same-site", "text/plain")]
    [InlineData("same-site", "application/x-www-form-urlencoded")]
    public async Task Troca_de_outro_site_com_corpo_que_nao_e_json_responde_403(string fetchSite, string contentType)
    {
        // Arrange
        var token = await OpenSessionAsync();
        var content = new StringContent("oi", Encoding.UTF8, contentType);

        // Act
        var response = await SendAsync(HttpMethod.Post, "/api/auth/change-password", content, token, fetchSite);

        // Assert
        await AssertRefusalAsync(response, 403, OtherSiteMessage);
        Assert.Empty(SetCookies(response));
        Assert.Equal("no-store", Header(response, "Cache-Control"));
        var session = Assert.Single(await ReadSessionsAsync());
        Assert.Null(session.RevokedAt);
        Assert.Null(Assert.Single(session.Tokens).ExchangedAt);
        Assert.Equal(200, (int)(await RefreshAsync(token)).StatusCode);
    }

    [Theory]
    [InlineData("change-password", "same-origin", 200)]
    [InlineData("change-password", "none", 200)]
    [InlineData("change-password", null, 200)]
    [InlineData("logout-all", "same-origin", 204)]
    [InlineData("logout-all", "none", 204)]
    [InlineData("logout-all", null, 204)]
    public async Task Pedido_do_proprio_site_ou_sem_o_cabecalho_passa(string action, string? fetchSite, int statusCode)
    {
        // Arrange
        var token = await OpenSessionAsync();
        string[] header = fetchSite is null ? [] : [fetchSite];

        // Act
        var response = await PostAsync(action, token, header);

        // Assert
        Assert.Equal(statusCode, (int)response.StatusCode);
    }

    [Fact]
    public async Task O_sexto_pedido_de_troca_do_minuto_responde_429_e_nao_troca_a_senha()
    {
        // Arrange
        var token = await OpenSessionAsync();
        var accepted = new List<int>();
        for (var index = 0; index < 5; index++)
        {
            // Sem a senha nova, o pedido passa pelo limite sem gastar tentativa.
            accepted.Add((int)(await ChangePasswordAsync(token, newPassword: null)).StatusCode);
        }

        // Act
        var response = await ChangePasswordAsync(token);

        // Assert
        Assert.All(accepted, status => Assert.Equal(400, status));
        await AssertRefusalAsync(response, 429, ChangeLimitMessage);
        Assert.Equal("60", Header(response, "Retry-After"));
        Assert.Equal("no-store", Header(response, "Cache-Control"));
        Assert.Empty(SetCookies(response));
        Assert.Equal(200, (int)(await LoginAsync()).StatusCode);
    }

    [Fact]
    public async Task O_limite_configurado_de_trocas_vale_no_lugar_do_padrao()
    {
        // Arrange
        Settings[PasswordChangeLimitKey] = "2";
        var first = await ChangePasswordAsync(null);
        var second = await ChangePasswordAsync(null);

        // Act
        var third = await ChangePasswordAsync(null);

        // Assert
        Assert.Equal([401, 401], [(int)first.StatusCode, (int)second.StatusCode]);
        await AssertRefusalAsync(third, 429, ChangeLimitMessage);
        Assert.Empty(SetCookies(third));
    }

    [Fact]
    public async Task O_limite_de_troca_nao_gasta_o_de_login_nem_o_do_login_o_de_troca()
    {
        // Arrange
        Settings[PasswordChangeLimitKey] = "1";
        Settings["RateLimiting:LoginsPerMinute"] = "1";
        await CreateAccountAsync();
        await ChangePasswordAsync(null);
        Assert.Equal(429, (int)(await ChangePasswordAsync(null)).StatusCode);

        // Act
        var login = await LoginAsync();
        var secondLogin = await LoginAsync();
        var change = await ChangePasswordAsync(null);

        // Assert
        Assert.Equal(200, (int)login.StatusCode);
        Assert.Equal(429, (int)secondLogin.StatusCode);
        await AssertRefusalAsync(change, 429, ChangeLimitMessage);
    }

    [Fact]
    public async Task A_saida_de_todos_fica_so_no_limite_total()
    {
        // Arrange
        Settings[PasswordChangeLimitKey] = "1";
        Settings["RateLimiting:LoginsPerMinute"] = "1";
        Settings["RateLimiting:RequestsPerMinute"] = "8";
        var accepted = new List<int>();
        for (var index = 0; index < 8; index++)
        {
            accepted.Add((int)(await LogoutAllAsync(null)).StatusCode);
        }

        // Act
        var response = await LogoutAllAsync(null);

        // Assert
        Assert.All(accepted, status => Assert.Equal(401, status));
        await AssertRefusalAsync(response, 429, RequestLimitMessage);
        Assert.Empty(SetCookies(response));
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData("application/problem+json")]
    [InlineData("application/x-www-form-urlencoded")]
    [InlineData("text/json")]
    [InlineData("application/json; charset=")]
    [InlineData(null)]
    public async Task Troca_com_outro_content_type_responde_415_sem_mudar_nada(string? contentType)
    {
        // Arrange
        var token = await OpenSessionAsync();
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(
            $$"""{"currentPassword":"{{Password}}","newPassword":"{{NewPassword}}"}"""));
        if (contentType is not null)
        {
            content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        }

        // Act
        var response = await SendAsync(HttpMethod.Post, "/api/auth/change-password", content, token);

        // Assert
        await AssertRefusalAsync(response, 415, "Não reconhecemos o formato dos dados enviados.");
        Assert.Empty(SetCookies(response));
        Assert.Equal("no-store", Header(response, "Cache-Control"));
        Assert.Equal(200, (int)(await LoginAsync()).StatusCode);
    }

    [Fact]
    public async Task As_duas_rotas_saem_com_no_store_no_sucesso_e_nas_recusas()
    {
        // Arrange
        var token = await OpenSessionAsync();

        // Act
        var badRequest = await ChangePasswordAsync(token, newPassword: null);
        var changed = await ChangePasswordAsync(token);
        var conflict = await ChangePasswordAsync(token);
        var logoutConflict = await LogoutAllAsync(token);
        var logout = await LogoutAllAsync(TokenFrom(changed));
        var unauthorized = await ChangePasswordAsync(null);
        var logoutUnauthorized = await LogoutAllAsync(null);
        var forbidden = await PostAsync("logout-all", token, ["cross-site"]);

        // Assert
        HttpResponseMessage[] responses =
        [
            badRequest, changed, conflict, logoutConflict, logout, unauthorized, logoutUnauthorized, forbidden,
        ];
        Assert.Equal(
            [400, 200, 409, 409, 204, 401, 401, 403], responses.Select(response => (int)response.StatusCode));
        Assert.All(responses, response => Assert.Equal("no-store", Header(response, "Cache-Control")));
    }

    private Task<HttpResponseMessage> PostAsync(string action, string token, string[] fetchSite) => SendAsync(
        HttpMethod.Post, $"/api/auth/{action}",
        action == "change-password"
            ? JsonContent.Create(new { currentPassword = Password, newPassword = NewPassword })
            : null,
        token, fetchSite);
}
