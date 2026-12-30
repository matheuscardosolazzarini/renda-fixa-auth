using Microsoft.EntityFrameworkCore;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-22 por HTTP, e a separação dela da RN-05.
public sealed class PasswordPauseEndpointTests : ApiTestBase
{
    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(5);

    // Os testes passam de 5 trocas por minuto: sem isto, o 429 seria o do limite por IP.
    public PasswordPauseEndpointTests(PostgreSqlFixture postgres)
        : base(postgres) => Settings[PasswordChangeLimitKey] = "100";

    [Fact]
    public async Task O_quinto_erro_ainda_responde_400_e_o_pedido_seguinte_429()
    {
        // Arrange
        var token = await OpenSessionAsync();
        await FailAsync(token, 4);

        // Act
        var fifth = await ChangePasswordAsync(token, WrongPassword);
        var wrong = await ChangePasswordAsync(token, WrongPassword);
        var right = await ChangePasswordAsync(token);

        // Assert
        await AssertRefusalAsync(fifth, 400, WrongCurrentMessage, "currentPassword");
        foreach (var response in new[] { wrong, right })
        {
            await AssertPausedAsync(response, "300");
        }

        Assert.Equal(Start + Pause, Assert.Single(await ReadSessionsAsync()).PasswordPausedUntil);
        Assert.Equal(200, (int)(await LoginAsync()).StatusCode);
    }

    [Fact]
    public async Task Quatro_erros_nao_pausam_a_troca()
    {
        // Arrange
        var token = await OpenSessionAsync();
        await FailAsync(token, 4);

        // Act
        var response = await ChangePasswordAsync(token);

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
    }

    [Fact]
    public async Task Tentativa_na_pausa_nao_a_estende_e_no_fim_exato_a_troca_volta()
    {
        // Arrange
        var token = await OpenSessionAsync();
        await FailAsync(token, 5);

        // Act
        Now = Start + TimeSpan.FromMinutes(3);
        var during = await ChangePasswordAsync(token, WrongPassword);
        Now = Start + Pause - Instant;
        var lastInstant = await ChangePasswordAsync(token);
        Now = Start + Pause;
        var atTheEnd = await ChangePasswordAsync(token);

        // Assert
        await AssertPausedAsync(during, "120");
        await AssertPausedAsync(lastInstant, "1");
        Assert.Equal(200, (int)atTheEnd.StatusCode);
    }

    [Fact]
    public async Task No_fim_da_pausa_a_contagem_esta_em_zero()
    {
        // Arrange
        var token = await OpenSessionAsync();
        await FailAsync(token, 5);
        Now = Start + Pause;

        // Act
        await FailAsync(token, 4);
        var response = await ChangePasswordAsync(token);

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
    }

    [Fact]
    public async Task Troca_certa_zera_a_contagem()
    {
        // Arrange
        var token = await OpenSessionAsync();
        await FailAsync(token, 4);
        var next = TokenFrom(await ChangePasswordAsync(token));
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await ChangePasswordAsync(next, WrongPassword);
        }

        // Act
        var response = await ChangePasswordAsync(next, NewPassword, Password);

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
    }

    [Fact]
    public async Task Renovar_nao_zera_a_contagem()
    {
        // Arrange
        var token = await OpenSessionAsync();
        await FailAsync(token, 4);
        var next = TokenFrom(await RefreshAsync(token));
        await FailAsync(next, 1);

        // Act
        var response = await ChangePasswordAsync(next);

        // Assert
        await AssertPausedAsync(response, "300");
    }

    [Fact]
    public async Task Sessao_pausada_continua_renovando_e_a_pausa_passa_junto()
    {
        // Arrange
        var token = await OpenSessionAsync();
        await FailAsync(token, 5);

        // Act
        var renewed = await RefreshAsync(token);
        var change = await ChangePasswordAsync(TokenFrom(renewed));
        var logout = await LogoutAsync(TokenFrom(renewed));

        // Assert
        Assert.Equal(200, (int)renewed.StatusCode);
        await AssertPausedAsync(change, "300");
        Assert.Equal(204, (int)logout.StatusCode);
    }

    [Fact]
    public async Task A_pausa_de_uma_sessao_nao_vale_para_outra_da_mesma_conta()
    {
        // Arrange
        var paused = await OpenSessionAsync();
        var other = TokenFrom(await LoginAsync());
        await FailAsync(paused, 5);

        // Act
        var response = await ChangePasswordAsync(other);

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
    }

    [Fact]
    public async Task Com_o_login_bloqueado_a_troca_funciona_e_o_bloqueio_segue_ate_o_fim_do_prazo()
    {
        // Arrange
        var token = await OpenSessionAsync();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await LoginAsync(password: WrongPassword);
        }

        // Act
        var change = await ChangePasswordAsync(token);
        var during = await LoginAsync(password: NewPassword);
        var lockoutEnd = await UseDatabaseAsync(context =>
            context.Users.Select(user => user.LockoutEnd).SingleAsync(CancellationToken));
        Now = Start + Pause;
        var after = await LoginAsync(password: NewPassword);

        // Assert
        Assert.Equal(200, (int)change.StatusCode);
        await AssertRefusalAsync(during, 401, RefusedMessage);
        Assert.Equal(Start + Pause, lockoutEnd);
        Assert.Equal(200, (int)after.StatusCode);
    }

    [Fact]
    public async Task Cinco_erros_na_troca_nao_mexem_na_contagem_nem_no_bloqueio_do_login()
    {
        // Arrange
        var token = await OpenSessionAsync();
        await LoginAsync(password: WrongPassword);
        await LoginAsync(password: WrongPassword);

        // Act
        await FailAsync(token, 5);
        var account = await UseDatabaseAsync(context => context.Users.AsNoTracking().SingleAsync(CancellationToken));
        var login = await LoginAsync();

        // Assert
        Assert.Equal((2, (DateTimeOffset?)null), (account.AccessFailedCount, account.LockoutEnd));
        Assert.Equal(200, (int)login.StatusCode);
    }

    private async Task FailAsync(string token, int times)
    {
        for (var attempt = 0; attempt < times; attempt++)
        {
            await AssertRefusalAsync(
                await ChangePasswordAsync(token, WrongPassword), 400, WrongCurrentMessage, "currentPassword");
        }
    }

    private static async Task AssertPausedAsync(HttpResponseMessage response, string retryAfter)
    {
        await AssertRefusalAsync(response, 429, PausedMessage);
        Assert.Equal(retryAfter, Header(response, "Retry-After"));
        Assert.Empty(SetCookies(response));
    }
}
