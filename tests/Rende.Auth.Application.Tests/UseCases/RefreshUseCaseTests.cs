using Microsoft.Extensions.Logging;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Common;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Domain.Entities;
using Rende.Auth.Domain.ValueObjects;

namespace Rende.Auth.Application.Tests.UseCases;

public sealed class RefreshUseCaseTests : UseCaseTestBase
{
    private const string Ended = "Sua sessão terminou. Entre de novo.";
    private const string JustExchanged = "Sua sessão acabou de ser renovada em outra aba. Tente de novo.";

    private static readonly TimeSpan Instant = TimeSpan.FromMicroseconds(1);

    private readonly Account _account;
    private readonly Session _session;
    private readonly string _token;

    public RefreshUseCaseTests()
    {
        _account = Accounts.Add(Email, Password);
        (_session, _token) = SeedSession(_account.Id);
    }

    [Fact]
    public async Task Renovacao_troca_o_token_e_responde_200()
    {
        // Arrange
        Clock.Now = Start + TimeSpan.FromHours(1);

        // Act
        var response = await Refresh().ExecuteAsync(_token);

        // Assert
        Assert.Equal(200, response.StatusCode);
        Assert.True(response.Success);
        Assert.Null(response.Message);
        Assert.Empty(response.Fields);
        Assert.Equal((_account.Id, Email), (response.Data!.Body.User.Id, response.Data.Body.User.Email));
        Assert.Equal(Clock.Now + AccessTokenLifetime, response.Data.Body.ExpiresAt);
        Assert.NotEqual(_token, response.Data.Cookie.Token);
        Assert.Equal(Clock.Now + SessionRules.IdleLifetime, response.Data.Cookie.ExpiresAt);
        var issued = Assert.Single(_session.Tokens, t => t.ExchangedAt is null);
        Assert.Equal(RefreshTokenSecret.HashOf(response.Data.Cookie.Token), issued.TokenHash);
        Assert.Empty(Logs);
    }

    [Fact]
    public async Task Vencimento_do_cookie_para_no_teto_de_30_dias()
    {
        // Arrange
        var token = _token;

        // Act
        ApiResponse<AuthResult> response = null!;
        for (var day = 6; day <= 24; day += 6)
        {
            Clock.Now = Start + TimeSpan.FromDays(day);
            response = await Refresh().ExecuteAsync(token);
            token = response.Data!.Cookie.Token;
        }

        // Assert
        Assert.Equal(Start + SessionRules.AbsoluteLifetime, response.Data!.Cookie.ExpiresAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Sem_cookie_responde_401(string? cookie)
    {
        // Arrange
        Journal.Clear();

        // Act
        var response = await Refresh().ExecuteAsync(cookie);

        // Assert
        AssertError(response, 401, Ended);
        Assert.Empty(Journal);
    }

    [Theory]
    [InlineData("token-que-ninguem-tem")]
    [InlineData("%%%;=\"\0 é 🙂")]
    [InlineData("\uD800")]
    public async Task Token_desconhecido_responde_401(string cookie)
    {
        // Arrange
        var expiresAt = _session.ExpiresAt;

        // Act
        var response = await Refresh().ExecuteAsync(cookie);

        // Assert
        AssertError(response, 401, Ended);
        Assert.Equal(expiresAt, _session.ExpiresAt);
        Assert.Empty(Logs);
    }

    [Fact]
    public async Task Sessao_revogada_responde_401()
    {
        // Arrange
        _session.Revoke(Start);

        // Act
        var response = await Refresh().ExecuteAsync(_token);

        // Assert
        AssertError(response, 401, Ended);
        Assert.Empty(Logs);
    }

    [Fact]
    public async Task Sessao_vencida_responde_401()
    {
        // Arrange
        Clock.Now = Start + SessionRules.IdleLifetime;

        // Act
        var response = await Refresh().ExecuteAsync(_token);

        // Assert
        AssertError(response, 401, Ended);
        Assert.Empty(Logs);
    }

    // RN-10

    [Fact]
    public async Task Token_trocado_ha_ate_10_segundos_responde_409_sem_revogar()
    {
        // Arrange
        ExchangeNow(_session, _token);
        Clock.Now = Start + SessionRules.ReuseGracePeriod;

        // Act
        var response = await Refresh().ExecuteAsync(_token);

        // Assert
        AssertError(response, 409, JustExchanged);
        Assert.Null(_session.RevokedAt);
        Assert.Empty(Logs);
    }

    [Fact]
    public async Task Token_reapresentado_depois_de_10_segundos_responde_401_e_revoga_a_sessao()
    {
        // Arrange
        var next = ExchangeNow(_session, _token);
        Clock.Now = Start + SessionRules.ReuseGracePeriod + Instant;

        // Act
        var response = await Refresh().ExecuteAsync(_token);
        var withNewToken = await Refresh().ExecuteAsync(next);

        // Assert
        AssertError(response, 401, Ended);
        AssertError(withNewToken, 401, Ended);
        Assert.NotNull(_session.RevokedAt);
    }

    // RN-20

    [Fact]
    public async Task Reuso_vai_para_o_log_em_warning_com_o_id_e_sem_o_token()
    {
        // Arrange
        var next = ExchangeNow(_session, _token);
        Clock.Now = Start + SessionRules.ReuseGracePeriod + Instant;

        // Act
        await Refresh().ExecuteAsync(_token);

        // Assert
        var entry = Assert.Single(Logs);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains(_account.Id.ToString(), entry.Message);
        AssertDoesNotContain(entry.Text, _token, next, Email, Password);
    }

    // D-8: a hora é lida dentro da mudança, depois da trava.

    [Fact]
    public async Task A_hora_da_troca_e_a_lida_depois_da_trava()
    {
        // Arrange
        var afterLock = Start + TimeSpan.FromMinutes(2);
        Sessions.WhileWaitingForTheLock = () => Clock.Now = afterLock;

        // Act
        await Refresh().ExecuteAsync(_token);

        // Assert
        Assert.Equal(afterLock, _session.LastUsedAt);
    }

    [Fact]
    public async Task Sessao_que_vence_enquanto_espera_a_trava_responde_401()
    {
        // Arrange
        Clock.Now = Start + SessionRules.IdleLifetime - Instant;
        Sessions.WhileWaitingForTheLock = () => Clock.Now = Start + SessionRules.IdleLifetime;

        // Act
        var response = await Refresh().ExecuteAsync(_token);

        // Assert
        AssertError(response, 401, Ended);
    }

    [Fact]
    public async Task Conta_que_nao_existe_mais_responde_401()
    {
        // Arrange
        Accounts.All.Clear();

        // Act
        var response = await Refresh().ExecuteAsync(_token);

        // Assert
        AssertError(response, 401, Ended);
    }

    private static void AssertError(ApiResponse<AuthResult> response, int status, string message)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.False(response.Success);
        Assert.Equal(message, response.Message);
        Assert.Empty(response.Fields);
        Assert.Null(response.Data);
    }
}
