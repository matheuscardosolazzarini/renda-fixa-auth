using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-08 a RN-11 por HTTP.
public sealed class SessionEndpointTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    private const string JustExchangedMessage = "Sua sessão acabou de ser renovada em outra aba. Tente de novo.";

    [Fact]
    public async Task Sessao_sem_uso_renova_um_instante_antes_de_7_dias()
    {
        // Arrange
        var token = await OpenSessionAsync();
        Now = Start + TimeSpan.FromDays(7) - Instant;

        // Act
        var response = await RefreshAsync(token);

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
        Assert.NotEqual(token, TokenFrom(response));
        var data = (await ReadJsonAsync(response)).GetProperty("data");
        Assert.Equal(Email, data.GetProperty("user").GetProperty("email").GetString());
    }

    [Fact]
    public async Task Sessao_sem_uso_termina_aos_7_dias_exatos()
    {
        // Arrange
        var token = await OpenSessionAsync();
        Now = Start + TimeSpan.FromDays(7);

        // Act
        var response = await RefreshAsync(token);

        // Assert
        await AssertRefusalAsync(response, 401, EndedMessage);
    }

    [Fact]
    public async Task O_uso_nao_empurra_o_teto_de_30_dias()
    {
        // Arrange
        var token = await OpenSessionAsync();
        foreach (var day in new[] { 6, 12, 18, 24 })
        {
            Now = Start + TimeSpan.FromDays(day);
            token = TokenFrom(await RefreshAsync(token));
        }

        // Act
        Now = Start + TimeSpan.FromDays(30) - Instant;
        var justBefore = await RefreshAsync(token);
        Now = Start + TimeSpan.FromDays(30);
        var atTheCap = await RefreshAsync(TokenFrom(justBefore));

        // Assert
        Assert.Equal(200, (int)justBefore.StatusCode);
        await AssertRefusalAsync(atTheCap, 401, EndedMessage);
    }

    [Fact]
    public async Task Renovacao_sem_cookie_ou_com_token_desconhecido_responde_401()
    {
        // Arrange
        await OpenSessionAsync();

        // Act
        var withoutCookie = await RefreshAsync(null);
        var unknown = await RefreshAsync("token-que-ninguem-emitiu");

        // Assert
        await AssertRefusalAsync(withoutCookie, 401, EndedMessage);
        await AssertRefusalAsync(unknown, 401, EndedMessage);
    }

    [Fact]
    public async Task Token_trocado_ha_10_segundos_responde_409_sem_mexer_no_cookie_nem_revogar()
    {
        // Arrange
        var first = await OpenSessionAsync();
        var second = TokenFrom(await RefreshAsync(first));
        Now = Start + TimeSpan.FromSeconds(10);

        // Act
        var response = await RefreshAsync(first);

        // Assert
        await AssertRefusalAsync(response, 409, JustExchangedMessage);
        Assert.Empty(SetCookies(response));
        Assert.Equal(200, (int)(await RefreshAsync(second)).StatusCode);
    }

    [Fact]
    public async Task Token_reapresentado_um_instante_depois_de_10_segundos_revoga_a_sessao()
    {
        // Arrange
        var first = await OpenSessionAsync();
        var second = TokenFrom(await RefreshAsync(first));
        Now = Start + TimeSpan.FromSeconds(10) + Instant;

        // Act
        var reused = await RefreshAsync(first);
        var newest = await RefreshAsync(second);

        // Assert
        await AssertRefusalAsync(reused, 401, EndedMessage);
        await AssertRefusalAsync(newest, 401, EndedMessage);
        Assert.Equal(Now, Assert.Single(await ReadSessionsAsync()).RevokedAt);
    }

    [Fact]
    public async Task Sessao_encerrada_responde_401_mesmo_dentro_dos_10_segundos()
    {
        // Arrange
        var first = await OpenSessionAsync();
        var second = TokenFrom(await RefreshAsync(first));
        await LogoutAsync(second);
        Now = Start + TimeSpan.FromSeconds(5);

        // Act
        var response = await RefreshAsync(first);

        // Assert
        await AssertRefusalAsync(response, 401, EndedMessage);
    }

    [Fact]
    public async Task Saida_revoga_a_sessao_e_responde_204_sem_corpo()
    {
        // Arrange
        var token = await OpenSessionAsync();

        // Act
        var response = await LogoutAsync(token);

        // Assert
        Assert.Equal(204, (int)response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(CancellationToken));
        Assert.Null(response.Content.Headers.ContentType);
        Assert.Equal(Start, Assert.Single(await ReadSessionsAsync()).RevokedAt);
        Assert.Equal(401, (int)(await RefreshAsync(token)).StatusCode);
    }

    [Theory]
    [InlineData("sem cookie")]
    [InlineData("token desconhecido")]
    [InlineData("repetida")]
    public async Task Saida_sem_sessao_para_encerrar_tambem_responde_204(string situation)
    {
        // Arrange
        var token = await OpenSessionAsync();
        if (situation == "repetida")
        {
            await LogoutAsync(token);
        }

        // Act
        var response = await LogoutAsync(situation switch
        {
            "sem cookie" => null,
            "token desconhecido" => "token-que-ninguem-emitiu",
            _ => token,
        });

        // Assert
        Assert.Equal(204, (int)response.StatusCode);
    }

    [Fact]
    public async Task Saida_com_um_token_ja_trocado_encerra_a_sessao_dele()
    {
        // Arrange
        var first = await OpenSessionAsync();
        var second = TokenFrom(await RefreshAsync(first));

        // Act
        var response = await LogoutAsync(first);

        // Assert
        Assert.Equal(204, (int)response.StatusCode);
        Assert.Equal(401, (int)(await RefreshAsync(second)).StatusCode);
    }

    [Fact]
    public async Task Saida_de_uma_sessao_deixa_a_outra_da_mesma_conta_de_pe()
    {
        // Arrange
        var first = await OpenSessionAsync();
        var second = TokenFrom(await LoginAsync());

        // Act
        await LogoutAsync(first);

        // Assert
        Assert.Equal(401, (int)(await RefreshAsync(first)).StatusCode);
        Assert.Equal(200, (int)(await RefreshAsync(second)).StatusCode);
    }

    [Theory]
    [InlineData("login")]
    [InlineData("register")]
    public async Task Entrar_de_novo_encerra_a_sessao_do_cookie_recebido(string action)
    {
        // Arrange
        var old = await OpenSessionAsync();

        // Act
        var response = action == "login"
            ? await LoginAsync(token: old)
            : await RegisterAsync("outra@example.com", token: old);

        // Assert
        Assert.True(response.IsSuccessStatusCode);
        Assert.Equal(401, (int)(await RefreshAsync(old)).StatusCode);
        Assert.Equal(200, (int)(await RefreshAsync(TokenFrom(response))).StatusCode);
    }

    [Theory]
    [InlineData("login", Email, WrongPassword, 401)]
    [InlineData("login", "sem-arroba", Password, 400)]
    [InlineData("register", Email, Password, 409)]
    [InlineData("register", "outra@example.com", "curta", 400)]
    public async Task Entrada_recusada_nao_encerra_a_sessao_do_cookie_nem_mexe_nele(
        string action, string email, string password, int statusCode)
    {
        // Arrange
        var token = await OpenSessionAsync();

        // Act
        var response = action == "login"
            ? await LoginAsync(email, password, token)
            : await RegisterAsync(email, password, token);

        // Assert
        Assert.Equal(statusCode, (int)response.StatusCode);
        Assert.Empty(SetCookies(response));
        Assert.Equal(200, (int)(await RefreshAsync(token)).StatusCode);
    }

    [Fact]
    public async Task Cadastro_fechado_nao_encerra_a_sessao_do_cookie()
    {
        // Arrange
        Settings.Remove(RegistrationKey);
        await CreateAccountAsync();
        var token = TokenFrom(await LoginAsync());

        // Act
        var response = await RegisterAsync("outra@example.com", token: token);

        // Assert
        Assert.Equal(403, (int)response.StatusCode);
        Assert.Empty(SetCookies(response));
        Assert.Equal(200, (int)(await RefreshAsync(token)).StatusCode);
    }
}
