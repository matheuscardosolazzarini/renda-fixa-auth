using Microsoft.Extensions.Logging;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Common;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Domain.Entities;
using Rende.Auth.Domain.ValueObjects;

namespace Rende.Auth.Application.Tests.UseCases;

public sealed class ChangePasswordUseCaseTests : UseCaseTestBase
{
    private const string NewPassword = "girafa lampada tijolo verde";

    private const string Ended = "Sua sessão terminou. Entre de novo.";
    private const string JustExchanged = "Sua sessão acabou de ser renovada em outra aba. Tente de novo.";
    private const string CurrentMissing = "Informe a senha atual.";
    private const string CurrentWrong =
        "A senha atual está incorreta. Depois de várias tentativas seguidas, a troca fica pausada por alguns minutos.";
    private const string NewMissing = "Informe a senha nova.";
    private const string SameAsCurrent = "A senha nova precisa ser diferente da atual.";
    private const string DemoAccount = "A senha da conta de demonstração não pode ser trocada.";
    private const string CredentialChanged = "A senha desta conta acabou de mudar. Tente de novo.";
    private const string NoPassword = "Esta conta não tem senha para trocar.";
    private const string Paused =
        "A troca de senha está pausada, porque a senha atual foi informada errada várias vezes. "
        + "Espere alguns minutos e tente de novo.";

    private static readonly TimeSpan Instant = TimeSpan.FromMicroseconds(1);

    private readonly Account _account;
    private readonly Session _session;
    private readonly string _token;

    public ChangePasswordUseCaseTests()
    {
        _account = Accounts.Add(Email, Password);
        (_session, _token) = SeedSession(_account.Id);
    }

    // RN-21, sucesso

    [Fact]
    public async Task Troca_certa_responde_200_com_o_corpo_da_renovacao_e_o_token_novo()
    {
        // Arrange
        Clock.Now = Start + TimeSpan.FromHours(1);

        // Act
        var response = await ChangeAsync(Password, NewPassword);

        // Assert
        Assert.Equal(200, response.StatusCode);
        Assert.True(response.Success);
        Assert.Null(response.Message);
        Assert.Empty(response.Fields);
        Assert.Null(response.RetryAfter);
        Assert.Equal((_account.Id, Email), (response.Data!.Body.User.Id, response.Data.Body.User.Email));
        Assert.Equal(Clock.Now + AccessTokenLifetime, response.Data.Body.ExpiresAt);
        Assert.NotEqual(_token, response.Data.Cookie.Token);
        Assert.Equal(_session.ExpiresAt, response.Data.Cookie.ExpiresAt);
        Assert.Equal(Clock.Now + SessionRules.IdleLifetime, response.Data.Cookie.ExpiresAt);
        var issued = Assert.Single(_session.Tokens, t => t.ExchangedAt is null);
        Assert.Equal(RefreshTokenSecret.HashOf(response.Data.Cookie.Token), issued.TokenHash);
        Assert.Equal(Start, _session.StartedAt);
        Assert.Null(_session.RevokedAt);
        Assert.Equal(AccountServiceStub.HashOf(NewPassword), Sessions.SavedPassword!.Value);
    }

    [Fact]
    public async Task Troca_certa_encerra_as_outras_sessoes_da_conta_e_nao_as_de_outra()
    {
        // Arrange
        var (other, _) = SeedSession(_account.Id);
        var (stranger, _) = SeedSession(Accounts.Add("outra@example.com", Password).Id);

        // Act
        await ChangeAsync(Password, NewPassword);

        // Assert
        Assert.NotNull(other.RevokedAt);
        Assert.Null(stranger.RevokedAt);
        Assert.Null(_session.RevokedAt);
    }

    // D-18: a consulta, a conta, os dois hashes fora da trava e a gravação.
    [Theory]
    [InlineData(Password, 200)]
    [InlineData(WrongPassword, 400)]
    public async Task Com_a_senha_certa_ou_errada_o_caminho_ate_a_gravacao_e_o_mesmo(string current, int status)
    {
        // Arrange
        Journal.Clear();

        // Act
        var response = await ChangeAsync(current, NewPassword);

        // Assert
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(
            [
                "sessions.Change", "accounts.Find", "accounts.CheckPassword", "accounts.HashPassword",
                "sessions.ChangeWithAccount"
            ],
            Journal);
    }

    // RN-02 na troca

    [Theory]
    [InlineData(14, 400, "A senha precisa ter pelo menos 15 caracteres.")]
    [InlineData(15, 200, null)]
    [InlineData(128, 200, null)]
    [InlineData(129, 400, "A senha pode ter no máximo 128 caracteres.")]
    public async Task Tamanho_da_senha_nova_tem_os_dois_lados_de_cada_limite(int length, int status, string? message)
    {
        // Arrange
        // Sem repetir uma letra só, que cairia na lista de senhas comuns.
        var newPassword = string.Concat(Enumerable.Repeat("kv7!qz#", 20))[..length];

        // Act
        var response = await ChangeAsync(Password, newPassword);

        // Assert
        Assert.Equal((status, message), (response.StatusCode, response.Message));
        Assert.Equal(status == 400 ? ["newPassword"] : [], response.Fields);
    }

    [Theory]
    [InlineData(ListedPassword, "Esta senha é muito comum. Escolha outra.")]
    [InlineData("ILoveYouILoveYou", "Esta senha é muito comum. Escolha outra.")]
    public async Task Senha_nova_comum_e_recusada_tambem_com_maiusculas_trocadas(string newPassword, string message)
    {
        // Arrange
        Journal.Clear();

        // Act
        var response = await ChangeAsync(WrongPassword, newPassword);

        // Assert
        AssertRefusedWithoutAttempt(response, message, "newPassword");
    }

    [Theory]
    [InlineData("pessoa.de.teste@example.com")]
    [InlineData("PESSOA.DE.TESTE@Example.COM")]
    public async Task Senha_nova_igual_ao_e_mail_da_conta_e_recusada(string newPassword)
    {
        // Arrange
        var account = Accounts.Add("Pessoa.De.Teste@example.com", Password);
        var (_, token) = SeedSession(account.Id);
        Journal.Clear();

        // Act
        var response = await ChangeAsync(WrongPassword, newPassword, token);

        // Assert
        AssertRefusedWithoutAttempt(response, "A senha não pode ser igual ao e-mail.", "newPassword");
    }

    [Fact]
    public async Task Senha_nova_identica_a_atual_e_recusada()
    {
        // Arrange
        Journal.Clear();

        // Act
        var response = await ChangeAsync(Password, Password);

        // Assert
        AssertRefusedWithoutAttempt(response, SameAsCurrent, "newPassword");
    }

    [Fact]
    public async Task Senha_nova_que_so_difere_da_atual_em_maiusculas_e_aceita()
    {
        // Arrange
        var newPassword = Password.ToUpperInvariant();

        // Act
        var response = await ChangeAsync(Password, newPassword);

        // Assert
        Assert.Equal(200, response.StatusCode);
    }

    [Theory]
    [InlineData("curta")]
    [InlineData(ListedPassword)]
    public async Task Senha_atual_fora_da_regra_da_senha_nova_e_conferida_normalmente(string current)
    {
        // Arrange
        var account = Accounts.Add("antiga@example.com", current);
        var (_, token) = SeedSession(account.Id);

        // Act
        var response = await ChangeAsync(current, NewPassword, token);

        // Assert
        Assert.Equal(200, response.StatusCode);
    }

    // RN-21, recusas

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Sem_cookie_responde_401(string? cookie)
    {
        // Arrange
        Journal.Clear();

        // Act
        var response = await ChangeAsync(Password, NewPassword, cookie);

        // Assert
        AssertError(response, 401, Ended);
        Assert.Empty(Journal);
    }

    [Fact]
    public async Task Token_desconhecido_responde_401_sem_calcular_hash()
    {
        // Arrange
        Journal.Clear();

        // Act
        var response = await ChangeAsync(Password, NewPassword, "token-que-ninguem-tem");

        // Assert
        AssertError(response, 401, Ended);
        Assert.Equal(["sessions.Change"], Journal);
        Assert.Empty(Logs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Sessao_revogada_ou_vencida_responde_401_sem_calcular_hash(bool revoked)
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

        Journal.Clear();

        // Act
        var response = await ChangeAsync(Password, NewPassword);

        // Assert
        AssertError(response, 401, Ended);
        Assert.Equal(["sessions.Change"], Journal);
        Assert.Empty(Logs);
    }

    [Fact]
    public async Task Token_trocado_ha_ate_10_segundos_responde_409_sem_revogar()
    {
        // Arrange
        ExchangeNow(_session, _token);
        Clock.Now = Start + SessionRules.ReuseGracePeriod;
        Journal.Clear();

        // Act
        var response = await ChangeAsync(Password, NewPassword);

        // Assert
        AssertError(response, 409, JustExchanged);
        Assert.Null(_session.RevokedAt);
        Assert.Equal(["sessions.Change"], Journal);
        Assert.Empty(Logs);
    }

    [Fact]
    public async Task Token_trocado_ha_mais_de_10_segundos_revoga_a_sessao_e_nao_troca_a_senha()
    {
        // Arrange
        ExchangeNow(_session, _token);
        var (other, _) = SeedSession(_account.Id);
        Clock.Now = Start + SessionRules.ReuseGracePeriod + Instant;
        Journal.Clear();

        // Act
        var response = await ChangeAsync(Password, NewPassword);

        // Assert
        AssertError(response, 401, Ended);
        Assert.NotNull(_session.RevokedAt);
        Assert.Null(other.RevokedAt);
        Assert.Equal(["sessions.Change"], Journal);
        var entry = Assert.Single(Logs);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal(
            $"Token de renovação reapresentado depois da troca: a sessão da conta {_account.Id} foi revogada.",
            entry.Message);
        AssertDoesNotContain(entry.Text, _token, Email, Password, NewPassword);
    }

    [Theory]
    [InlineData("pessoa@example.com")]
    [InlineData("PESSOA@EXAMPLE.COM")]
    public async Task Conta_de_demonstracao_responde_403_com_qualquer_caixa_no_e_mail(string demoEmail)
    {
        // Arrange
        Journal.Clear();

        // Act
        var response = await ChangePassword(demoEmail)
            .ExecuteAsync(new ChangePasswordRequest(Password, NewPassword), _token);

        // Assert
        AssertError(response, 403, DemoAccount);
        AssertNothingChanged();
        Assert.Equal(["sessions.Change", "accounts.Find"], Journal);
        Assert.Empty(Logs);
    }

    [Fact]
    public async Task Com_outra_conta_de_demonstracao_a_troca_acontece()
    {
        // Arrange
        var useCase = ChangePassword("demonstracao@example.com");

        // Act
        var response = await useCase.ExecuteAsync(new ChangePasswordRequest(Password, NewPassword), _token);

        // Assert
        Assert.Equal(200, response.StatusCode);
    }

    [Fact]
    public async Task Conta_sem_senha_responde_403_e_continua_sem_senha()
    {
        // Arrange
        var account = Accounts.Add("externa@example.com", "", hasPassword: false);
        var (_, token) = SeedSession(account.Id);
        Journal.Clear();

        // Act
        var response = await ChangeAsync(Password, NewPassword, token);

        // Assert
        AssertError(response, 403, NoPassword);
        Assert.Null(Sessions.SavedPassword);
        Assert.Equal(["sessions.Change", "accounts.Find"], Journal);
    }

    [Fact]
    public async Task Senha_que_some_antes_da_conferencia_responde_como_conta_sem_senha()
    {
        // Arrange
        Accounts.PasswordIsGoneAtTheCheck = true;

        // Act
        var response = await ChangeAsync(Password, NewPassword);

        // Assert
        AssertError(response, 403, NoPassword);
        AssertNothingChanged();
        Assert.DoesNotContain("sessions.ChangeWithAccount", Journal);
    }

    [Fact]
    public async Task Conta_que_nao_existe_mais_responde_401()
    {
        // Arrange
        Accounts.All.Clear();

        // Act
        var response = await ChangeAsync(Password, NewPassword);

        // Assert
        AssertError(response, 401, Ended);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("                    ")]
    public async Task Senha_atual_nao_informada_responde_400(string? current)
    {
        // Arrange
        Journal.Clear();

        // Act
        var response = await ChangeAsync(current, NewPassword);

        // Assert
        AssertRefusedWithoutAttempt(response, CurrentMissing, "currentPassword");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("                    ")]
    public async Task Senha_nova_nao_informada_responde_400(string? newPassword)
    {
        // Arrange
        Journal.Clear();

        // Act
        var response = await ChangeAsync(WrongPassword, newPassword);

        // Assert
        AssertRefusedWithoutAttempt(response, NewMissing, "newPassword");
    }

    [Fact]
    public async Task Com_as_duas_senhas_nao_informadas_a_resposta_aponta_so_a_atual()
    {
        // Arrange
        Journal.Clear();

        // Act
        var response = await ChangeAsync(null, null);

        // Assert
        AssertRefusedWithoutAttempt(response, CurrentMissing, "currentPassword");
    }

    // A ordem das recusas da RN-21.

    [Fact]
    public async Task A_sessao_e_conferida_antes_da_conta_de_demonstracao()
    {
        // Arrange
        ExchangeNow(_session, _token);

        // Act
        var response = await ChangePassword(Email).ExecuteAsync(new ChangePasswordRequest(null, null), _token);

        // Assert
        AssertError(response, 409, JustExchanged);
    }

    [Fact]
    public async Task A_conta_de_demonstracao_vem_antes_da_falta_de_senha_da_pausa_e_dos_campos()
    {
        // Arrange
        var account = Accounts.Add("externa@example.com", "", hasPassword: false);
        var (session, token) = SeedSession(account.Id);
        Pause(session);

        // Act
        var response = await ChangePassword("externa@example.com")
            .ExecuteAsync(new ChangePasswordRequest(null, null), token);

        // Assert
        AssertError(response, 403, DemoAccount);
    }

    [Fact]
    public async Task A_falta_de_senha_na_conta_vem_antes_da_pausa_e_dos_campos()
    {
        // Arrange
        var account = Accounts.Add("externa@example.com", "", hasPassword: false);
        var (session, token) = SeedSession(account.Id);
        Pause(session);

        // Act
        var response = await ChangeAsync(null, null, token);

        // Assert
        AssertError(response, 403, NoPassword);
    }

    [Fact]
    public async Task A_pausa_vem_antes_dos_campos()
    {
        // Arrange
        Pause(_session);

        // Act
        var response = await ChangeAsync(null, null);

        // Assert
        AssertError(response, 429, Paused);
    }

    // RN-21, item 6, e RN-22

    [Fact]
    public async Task Senha_atual_errada_responde_400_conta_o_erro_e_nao_muda_nada()
    {
        // Arrange
        var (other, _) = SeedSession(_account.Id);

        // Act
        var response = await ChangeAsync(WrongPassword, NewPassword);

        // Assert
        AssertError(response, 400, CurrentWrong, "currentPassword");
        Assert.Equal(1, _session.PasswordFailures);
        Assert.Null(other.RevokedAt);
        AssertNothingChanged();
    }

    [Fact]
    public async Task O_quarto_erro_nao_pausa()
    {
        // Arrange
        Fail(_session, times: 3);
        await ChangeAsync(WrongPassword, NewPassword);

        // Act
        var response = await ChangeAsync(Password, NewPassword);

        // Assert
        Assert.Equal(200, response.StatusCode);
    }

    [Theory]
    [InlineData(Password)]
    [InlineData(WrongPassword)]
    public async Task O_quinto_erro_ainda_responde_400_e_o_pedido_seguinte_429_sem_calcular_hash(string afterwards)
    {
        // Arrange
        Fail(_session, times: 4);
        var fifth = await ChangeAsync(WrongPassword, NewPassword);
        Journal.Clear();

        // Act
        var response = await ChangeAsync(afterwards, NewPassword);

        // Assert
        AssertError(fifth, 400, CurrentWrong, "currentPassword");
        AssertPaused(response, SessionRules.PasswordPause);
        Assert.Equal(["sessions.Change", "accounts.Find"], Journal);
        AssertNothingChanged();
    }

    [Fact]
    public async Task No_ultimo_instante_da_pausa_o_429_diz_quanto_falta()
    {
        // Arrange
        Pause(_session);
        Clock.Now = Start + SessionRules.PasswordPause - Instant;

        // Act
        var response = await ChangeAsync(Password, NewPassword);

        // Assert
        AssertPaused(response, Instant);
        Assert.Equal(Start + SessionRules.PasswordPause, _session.PasswordPausedUntil);
    }

    [Fact]
    public async Task No_fim_da_pausa_a_troca_volta_com_a_contagem_em_zero()
    {
        // Arrange
        Pause(_session);
        Clock.Now = Start + SessionRules.PasswordPause;

        // Act
        var response = await ChangeAsync(WrongPassword, NewPassword);

        // Assert
        AssertError(response, 400, CurrentWrong, "currentPassword");
        Assert.Equal(1, _session.PasswordFailures);
    }

    [Fact]
    public async Task Troca_certa_zera_a_contagem()
    {
        // Arrange
        Fail(_session, times: 4);

        // Act
        await ChangeAsync(Password, NewPassword);

        // Assert
        Assert.Equal(0, _session.PasswordFailures);
    }

    [Fact]
    public async Task A_pausa_de_uma_sessao_nao_pausa_as_outras_da_conta()
    {
        // Arrange
        Pause(_session);
        var (_, token) = SeedSession(_account.Id);

        // Act
        var response = await ChangeAsync(Password, NewPassword, token);

        // Assert
        Assert.Equal(200, response.StatusCode);
    }

    // D-18, passo 4: o que mudou durante o hash.

    [Theory]
    [InlineData(Password)]
    [InlineData(WrongPassword)]
    public async Task Pausa_gravada_durante_o_hash_responde_429_para_a_senha_certa_e_a_errada(string current)
    {
        // Arrange
        Accounts.WhileCheckingThePassword = () => Pause(_session);

        // Act
        var response = await ChangeAsync(current, NewPassword);

        // Assert
        AssertPaused(response, SessionRules.PasswordPause);
        Assert.Equal(0, _session.PasswordFailures);
        AssertNothingChanged();
    }

    [Theory]
    [InlineData(Password)]
    [InlineData(WrongPassword)]
    public async Task Token_renovado_durante_o_hash_responde_409_sem_contar_erro(string current)
    {
        // Arrange
        Accounts.WhileCheckingThePassword = () => ExchangeNow(_session, _token);

        // Act
        var response = await ChangeAsync(current, NewPassword);

        // Assert
        AssertError(response, 409, JustExchanged);
        Assert.Equal(0, _session.PasswordFailures);
        Assert.Null(Sessions.SavedPassword);
    }

    [Theory]
    [InlineData(Password)]
    [InlineData(WrongPassword)]
    public async Task Senha_mudada_durante_o_hash_responde_409_sem_contar_erro_nem_gravar(string current)
    {
        // Arrange
        var (other, _) = SeedSession(_account.Id);
        Accounts.WhileCheckingThePassword = () => Accounts.ChangeStamp(_account.Id);

        // Act
        var response = await ChangeAsync(current, NewPassword);

        // Assert
        AssertError(response, 409, CredentialChanged);
        Assert.Equal(0, _session.PasswordFailures);
        Assert.Null(other.RevokedAt);
        AssertNothingChanged();
        Assert.Empty(Logs);
    }

    [Fact]
    public async Task Sessao_que_vence_enquanto_espera_a_trava_da_conta_responde_401()
    {
        // Arrange
        Clock.Now = Start + SessionRules.IdleLifetime - Instant;
        Sessions.WhileWaitingForTheAccountLock = () => Clock.Now = Start + SessionRules.IdleLifetime;

        // Act
        var response = await ChangeAsync(Password, NewPassword);

        // Assert
        AssertError(response, 401, Ended);
        AssertNothingChanged();
    }

    [Fact]
    public async Task A_hora_da_gravacao_e_a_lida_depois_da_trava()
    {
        // Arrange
        var afterLock = Start + TimeSpan.FromMinutes(2);
        Sessions.WhileWaitingForTheAccountLock = () => Clock.Now = afterLock;

        // Act
        await ChangeAsync(Password, NewPassword);

        // Assert
        Assert.Equal(afterLock, _session.LastUsedAt);
    }

    // RN-20 e D-23

    [Fact]
    public async Task A_troca_vai_para_o_log_com_o_id_e_a_quantidade_de_outras_sessoes_que_valiam()
    {
        // Arrange
        var (expired, _) = SeedSession(_account.Id);
        Clock.Now = Start + SessionRules.IdleLifetime - Instant;
        var (_, token) = SeedSession(_account.Id);
        SeedSession(_account.Id);
        Clock.Now = Start + SessionRules.IdleLifetime;

        // Act
        var response = await ChangeAsync(Password, NewPassword, token);

        // Assert
        var entry = Assert.Single(Logs);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal($"Senha trocada na conta {_account.Id}. Outras sessões encerradas: 1.", entry.Message);
        Assert.NotNull(expired.RevokedAt);
        AssertDoesNotContain(
            entry.Text, token, response.Data!.Cookie.Token, response.Data.Body.AccessToken, Email, Password,
            NewPassword, _account.CredentialStamp!);
    }

    [Fact]
    public async Task Senha_atual_errada_vai_para_o_log_em_information()
    {
        // Arrange
        var current = WrongPassword;

        // Act
        await ChangeAsync(current, NewPassword);

        // Assert
        var entry = Assert.Single(Logs);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal($"Senha atual errada na troca de senha da conta {_account.Id}.", entry.Message);
        AssertDoesNotContain(entry.Text, _token, Email, Password, current, NewPassword, _account.CredentialStamp!);
    }

    [Fact]
    public async Task O_inicio_da_pausa_vai_para_o_log_em_warning_uma_vez()
    {
        // Arrange
        Fail(_session, times: 4);

        // Act
        await ChangeAsync(WrongPassword, NewPassword);
        await ChangeAsync(WrongPassword, NewPassword);

        // Assert
        Assert.Equal([LogLevel.Information, LogLevel.Warning], Logs.Select(entry => entry.Level));
        Assert.Equal(
            $"Troca de senha da conta {_account.Id} pausada por 5 minutos depois de 5 erros seguidos.",
            Logs[1].Message);
        AssertDoesNotContain(Logs[1].Text, _token, Email, Password, WrongPassword, NewPassword);
    }

    [Theory]
    [InlineData(Password)]
    [InlineData(WrongPassword)]
    public async Task Gravacao_que_falha_nao_deixa_evento_no_log(string current)
    {
        // Arrange
        Sessions.FailsToSave = true;

        // Act
        var failure = await Record.ExceptionAsync(() => ChangeAsync(current, NewPassword));

        // Assert
        Assert.IsType<InvalidOperationException>(failure);
        Assert.Empty(Logs);
    }

    private Task<ApiResponse<AuthResult>> ChangeAsync(string? current, string? newPassword) =>
        ChangeAsync(current, newPassword, _token);

    private Task<ApiResponse<AuthResult>> ChangeAsync(string? current, string? newPassword, string? token) =>
        ChangePassword().ExecuteAsync(new ChangePasswordRequest(current, newPassword), token);

    private void Fail(Session session, int times)
    {
        for (var attempt = 0; attempt < times; attempt++)
        {
            session.AttemptPassword(false, Clock.Now);
        }
    }

    private void Pause(Session session) => Fail(session, SessionRules.MaxPasswordFailures);

    // Senha e token como estavam: o que cada recusa não pode mudar.
    private void AssertNothingChanged()
    {
        Assert.Null(Sessions.SavedPassword);
        Assert.Null(Assert.Single(_session.Tokens).ExchangedAt);
    }

    // RN-21, item 5: não gasta tentativa nem calcula hash.
    private void AssertRefusedWithoutAttempt(ApiResponse<AuthResult> response, string message, string field)
    {
        AssertError(response, 400, message, field);
        Assert.Equal(["sessions.Change", "accounts.Find"], Journal);
        Assert.Equal(0, _session.PasswordFailures);
        AssertNothingChanged();
        Assert.Empty(Logs);
    }

    private static void AssertPaused(ApiResponse<AuthResult> response, TimeSpan retryAfter)
    {
        AssertError(response, 429, Paused);
        Assert.Equal(retryAfter, response.RetryAfter);
    }

    private static void AssertError(
        ApiResponse<AuthResult> response, int status, string message, params string[] fields)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.False(response.Success);
        Assert.Equal(message, response.Message);
        Assert.Equal(fields, response.Fields);
        Assert.Null(response.Data);
    }
}
