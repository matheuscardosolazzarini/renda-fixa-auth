using System.Text;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-24 por HTTP.
public sealed class LogoutAllEndpointTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    [Fact]
    public async Task Encerra_todas_as_sessoes_da_conta_responde_204_sem_corpo_e_apaga_o_cookie()
    {
        // Arrange
        var token = await OpenSessionAsync();
        var second = TokenFrom(await LoginAsync());
        var third = TokenFrom(await LoginAsync());
        await CreateAccountAsync("outra@example.com");
        var stranger = TokenFrom(await LoginAsync("outra@example.com"));

        // Act
        var response = await LogoutAllAsync(token);

        // Assert
        Assert.Equal(204, (int)response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(CancellationToken));
        Assert.Null(response.Content.Headers.ContentType);
        Assert.Equal("no-store", Header(response, "Cache-Control"));
        AssertCookieDeleted(response);
        foreach (var ended in new[] { token, second, third })
        {
            await AssertRefusalAsync(await RefreshAsync(ended), 401, EndedMessage);
        }

        Assert.Equal(200, (int)(await RefreshAsync(stranger)).StatusCode);
        Assert.Equal(200, (int)(await LoginAsync()).StatusCode);
    }

    [Theory]
    [InlineData("sem cookie")]
    [InlineData("token desconhecido")]
    [InlineData("vencida")]
    [InlineData("encerrada")]
    public async Task Sem_sessao_valida_responde_401_apaga_o_cookie_e_nao_encerra_as_outras(string situation)
    {
        // Arrange
        var token = await OpenSessionAsync();
        Now = Start + TimeSpan.FromDays(1);
        var other = TokenFrom(await LoginAsync());
        if (situation == "vencida")
        {
            Now = Start + TimeSpan.FromDays(7);
        }

        if (situation == "encerrada")
        {
            await LogoutAsync(token);
        }

        // Act
        var response = await LogoutAllAsync(situation switch
        {
            "sem cookie" => null,
            "token desconhecido" => "token-que-ninguem-emitiu",
            _ => token,
        });

        // Assert
        await AssertRefusalAsync(response, 401, EndedMessage);
        AssertCookieDeleted(response);
        Assert.Equal(200, (int)(await RefreshAsync(other)).StatusCode);
    }

    [Fact]
    public async Task Token_trocado_ha_10_segundos_responde_409_sem_mexer_no_cookie_nem_encerrar_nada()
    {
        // Arrange
        var token = await OpenSessionAsync();
        var other = TokenFrom(await LoginAsync());
        var next = TokenFrom(await RefreshAsync(token));
        Now = Start + TimeSpan.FromSeconds(10);

        // Act
        var response = await LogoutAllAsync(token);

        // Assert
        await AssertRefusalAsync(response, 409, JustExchangedMessage);
        Assert.Empty(SetCookies(response));
        Assert.Equal(200, (int)(await RefreshAsync(next)).StatusCode);
        Assert.Equal(200, (int)(await RefreshAsync(other)).StatusCode);
    }

    [Fact]
    public async Task Token_reapresentado_depois_de_10_segundos_encerra_so_a_propria_sessao()
    {
        // Arrange
        var token = await OpenSessionAsync();
        var other = TokenFrom(await LoginAsync());
        var next = TokenFrom(await RefreshAsync(token));
        Now = Start + TimeSpan.FromSeconds(10) + Instant;

        // Act
        var response = await LogoutAllAsync(token);

        // Assert
        await AssertRefusalAsync(response, 401, EndedMessage);
        AssertCookieDeleted(response);
        await AssertRefusalAsync(await RefreshAsync(next), 401, EndedMessage);
        Assert.Equal(200, (int)(await RefreshAsync(other)).StatusCode);
    }

    // A rota não lê corpo: o que vier é ignorado.
    [Fact]
    public async Task O_corpo_do_pedido_e_ignorado()
    {
        // Arrange
        var token = await OpenSessionAsync();
        var content = new StringContent("qualquer coisa", Encoding.UTF8, "text/plain");

        // Act
        var response = await SendAsync(HttpMethod.Post, "/api/auth/logout-all", content, token);

        // Assert
        Assert.Equal(204, (int)response.StatusCode);
    }
}
