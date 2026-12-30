using Microsoft.Extensions.Logging;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Common;
using Rende.Auth.Domain.Entities;
using Rende.Auth.Domain.ValueObjects;

namespace Rende.Auth.Application.Tests.UseCases;

public sealed class LogoutAllUseCaseTests : UseCaseTestBase
{
    private const string Ended = "Sua sessão terminou. Entre de novo.";
    private const string JustExchanged = "Sua sessão acabou de ser renovada em outra aba. Tente de novo.";

    private static readonly TimeSpan Instant = TimeSpan.FromMicroseconds(1);

    private readonly Account _account;
    private readonly Session _session;
    private readonly string _token;
    private readonly Session _other;

    public LogoutAllUseCaseTests()
    {
        _account = Accounts.Add(Email, Password);
        (_session, _token) = SeedSession(_account.Id);
        (_other, _) = SeedSession(_account.Id);
    }

    [Fact]
    public async Task Sair_de_todos_responde_204_e_encerra_todas_as_sessoes_da_conta()
    {
        // Arrange
        var (stranger, _) = SeedSession(Accounts.Add("outra@example.com", Password).Id);

        // Act
        var response = await LogoutAll().ExecuteAsync(_token);

        // Assert
        Assert.Equal(204, response.StatusCode);
        Assert.True(response.Success);
        Assert.Null(response.Message);
        Assert.Null(response.Data);
        Assert.Equal(Start, _session.RevokedAt);
        Assert.Equal(Start, _other.RevokedAt);
        Assert.Null(stranger.RevokedAt);
    }

    // Não pede a senha (D-21), então não confere nem calcula hash.
    [Fact]
    public async Task Sair_de_todos_nao_toca_na_conta()
    {
        // Arrange
        Journal.Clear();

        // Act
        await LogoutAll().ExecuteAsync(_token);

        // Assert
        Assert.Equal(["sessions.ChangeWithAccount"], Journal);
        Assert.Null(Sessions.SavedPassword);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Sem_cookie_responde_401(string? cookie)
    {
        // Arrange
        Journal.Clear();

        // Act
        var response = await LogoutAll().ExecuteAsync(cookie);

        // Assert
        AssertError(response, 401, Ended);
        Assert.Empty(Journal);
    }

    [Fact]
    public async Task Token_desconhecido_responde_401()
    {
        // Arrange
        var token = "token-que-ninguem-tem";

        // Act
        var response = await LogoutAll().ExecuteAsync(token);

        // Assert
        AssertError(response, 401, Ended);
        Assert.Null(_other.RevokedAt);
        Assert.Empty(Logs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Sessao_revogada_ou_vencida_responde_401_sem_encerrar_as_outras(bool revoked)
    {
        // Arrange
        if (revoked)
        {
            _session.Revoke(Start);
        }
        else
        {
            Clock.Now = Start + SessionRules.IdleLifetime;
        }

        // Act
        var response = await LogoutAll().ExecuteAsync(_token);

        // Assert
        AssertError(response, 401, Ended);
        Assert.Null(_other.RevokedAt);
        Assert.Empty(Logs);
    }

    [Fact]
    public async Task Token_trocado_ha_ate_10_segundos_responde_409_sem_encerrar_nada()
    {
        // Arrange
        ExchangeNow(_session, _token);
        Clock.Now = Start + SessionRules.ReuseGracePeriod;

        // Act
        var response = await LogoutAll().ExecuteAsync(_token);

        // Assert
        AssertError(response, 409, JustExchanged);
        Assert.Null(_session.RevokedAt);
        Assert.Null(_other.RevokedAt);
        Assert.Empty(Logs);
    }

    [Fact]
    public async Task Token_trocado_ha_mais_de_10_segundos_encerra_so_a_propria_sessao()
    {
        // Arrange
        ExchangeNow(_session, _token);
        Clock.Now = Start + SessionRules.ReuseGracePeriod + Instant;

        // Act
        var response = await LogoutAll().ExecuteAsync(_token);

        // Assert
        AssertError(response, 401, Ended);
        Assert.NotNull(_session.RevokedAt);
        Assert.Null(_other.RevokedAt);
        var entry = Assert.Single(Logs);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal(
            $"Token de renovação reapresentado depois da troca: a sessão da conta {_account.Id} foi revogada.",
            entry.Message);
        AssertDoesNotContain(entry.Text, _token, Email, Password);
    }

    [Fact]
    public async Task Sessao_que_vence_enquanto_espera_a_trava_da_conta_responde_401()
    {
        // Arrange
        Clock.Now = Start + SessionRules.IdleLifetime - Instant;
        Sessions.WhileWaitingForTheAccountLock = () => Clock.Now = Start + SessionRules.IdleLifetime;

        // Act
        var response = await LogoutAll().ExecuteAsync(_token);

        // Assert
        AssertError(response, 401, Ended);
        Assert.Null(_other.RevokedAt);
    }

    // RN-20: a quantidade inclui a deste aparelho e não conta as já vencidas.
    [Fact]
    public async Task A_saida_de_todos_vai_para_o_log_com_o_id_e_a_quantidade_de_sessoes()
    {
        // Arrange
        Clock.Now = Start + SessionRules.IdleLifetime - Instant;
        var (_, token) = SeedSession(_account.Id);
        SeedSession(_account.Id);
        Clock.Now = Start + SessionRules.IdleLifetime;

        // Act
        await LogoutAll().ExecuteAsync(token);

        // Assert
        var entry = Assert.Single(Logs);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal($"Saída de todos os aparelhos da conta {_account.Id}. Sessões encerradas: 2.", entry.Message);
        AssertDoesNotContain(entry.Text, token, Email, Password, _account.CredentialStamp!);
    }

    [Fact]
    public async Task Gravacao_que_falha_nao_deixa_evento_no_log()
    {
        // Arrange
        Sessions.FailsToSave = true;

        // Act
        var failure = await Record.ExceptionAsync(() => LogoutAll().ExecuteAsync(_token));

        // Assert
        Assert.IsType<InvalidOperationException>(failure);
        Assert.Empty(Logs);
    }

    private static void AssertError(ApiResponse<object> response, int status, string message)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.False(response.Success);
        Assert.Equal(message, response.Message);
        Assert.Empty(response.Fields);
        Assert.Null(response.Data);
    }
}
