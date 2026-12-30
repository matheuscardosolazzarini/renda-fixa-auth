using Microsoft.Extensions.Logging;
using Rende.Auth.Application.Common;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Domain.ValueObjects;

namespace Rende.Auth.Application.Tests.UseCases;

public sealed class LoginUseCaseTests : UseCaseTestBase
{
    private const string Refused =
        "E-mail ou senha incorretos. Depois de várias tentativas seguidas, a entrada fica bloqueada por alguns minutos.";

    [Fact]
    public async Task Login_certo_responde_200_com_o_e_mail_como_foi_cadastrado()
    {
        // Arrange
        var account = Accounts.Add(Email, Password);

        // Act
        var response = await Login().ExecuteAsync(new LoginRequest(" pESSOA@eXAMPLE.cOM ", Password), null);

        // Assert
        Assert.Equal(200, response.StatusCode);
        Assert.True(response.Success);
        Assert.Null(response.Message);
        Assert.Empty(response.Fields);
        Assert.Equal((account.Id, Email), (response.Data!.Body.User.Id, response.Data.Body.User.Email));
        Assert.Equal(Start + AccessTokenLifetime, response.Data.Body.ExpiresAt);
        var session = Assert.Single(Sessions.All);
        Assert.Equal(account.Id, session.UserId);
        Assert.Equal(
            RefreshTokenSecret.HashOf(response.Data.Cookie.Token), Assert.Single(session.Tokens).TokenHash);
        Assert.Equal(Start + SessionRules.IdleLifetime, response.Data.Cookie.ExpiresAt);
    }

    [Theory]
    [InlineData(null, "Informe o e-mail.", "email")]
    [InlineData("   ", "Informe o e-mail.", "email")]
    [InlineData("pessoa.example.com", "Confira o e-mail: ele precisa ser parecido com nome@exemplo.com.", "email")]
    public async Task E_mail_nao_informado_ou_malformado_responde_400(string? email, string message, string field)
    {
        // Arrange
        var request = new LoginRequest(email, Password);

        // Act
        var response = await Login().ExecuteAsync(request, null);

        // Assert
        AssertError(response, 400, message, field);
        Assert.Empty(Journal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("                    ")]
    public async Task Senha_nao_informada_responde_400(string? password)
    {
        // Arrange
        var request = new LoginRequest(Email, password);

        // Act
        var response = await Login().ExecuteAsync(request, null);

        // Assert
        AssertError(response, 400, "Informe a senha.", "password");
        Assert.Empty(Journal);
    }

    // RN-04: o login não passa pelas regras da senha nova.

    [Theory]
    [InlineData("14 caracteres!")]
    [InlineData("curta")]
    [InlineData(ListedPassword)]
    [InlineData(Email)]
    public async Task Senha_que_o_cadastro_recusaria_entra_no_login(string password)
    {
        // Arrange
        Accounts.Add(Email, password);

        // Act
        var response = await Login().ExecuteAsync(new LoginRequest(Email, password), null);

        // Assert
        Assert.Equal(200, response.StatusCode);
    }

    [Theory]
    [InlineData(14)]
    [InlineData(129)]
    public async Task Senha_errada_fora_do_tamanho_responde_401(int length)
    {
        // Arrange
        Accounts.Add(Email, Password);

        // Act
        var response = await Login().ExecuteAsync(new LoginRequest(Email, new string('k', length)), null);

        // Assert
        AssertError(response, 401, Refused);
        Assert.Equal(["accounts.Authenticate"], Journal);
    }

    [Theory]
    [InlineData(Email, WrongPassword)]
    [InlineData("ninguem@example.com", Password)]
    public async Task Recusa_responde_401_sem_campos_sem_sessao_e_sem_log_proprio(string email, string password)
    {
        // Arrange
        Accounts.Add(Email, Password);

        // Act
        var response = await Login().ExecuteAsync(new LoginRequest(email, password), null);

        // Assert
        AssertError(response, 401, Refused);
        Assert.Null(response.LogDetail);
        Assert.Empty(Sessions.All);
        // O motivo sai do serviço de contas: aqui não se repete.
        Assert.Empty(Logs);
    }

    // RN-11

    [Fact]
    public async Task Login_certo_cria_a_sessao_nova_antes_de_revogar_a_do_cookie()
    {
        // Arrange
        var account = Accounts.Add(Email, Password);
        var (previous, token) = SeedSession(account.Id);
        var (other, _) = SeedSession(account.Id);

        // Act
        await Login().ExecuteAsync(new LoginRequest(Email, Password), token);

        // Assert
        Assert.Equal(["accounts.Authenticate", "sessions.Add", "sessions.Change"], Journal);
        Assert.Equal(Start, previous.RevokedAt);
        Assert.Null(other.RevokedAt);
        Assert.Null(Assert.Single(Sessions.All, s => s != previous && s != other).RevokedAt);
    }

    [Theory]
    [InlineData(Email, WrongPassword)]
    [InlineData(Email, null)]
    [InlineData("sem-arroba", Password)]
    public async Task Login_recusado_nao_encerra_a_sessao_do_cookie(string email, string? password)
    {
        // Arrange
        var account = Accounts.Add(Email, Password);
        var (session, token) = SeedSession(account.Id);

        // Act
        await Login().ExecuteAsync(new LoginRequest(email, password), token);

        // Assert
        Assert.Null(session.RevokedAt);
        Assert.DoesNotContain("sessions.Change", Journal);
    }

    [Fact]
    public async Task Login_com_um_token_ja_trocado_no_cookie_encerra_a_sessao_dele()
    {
        // Arrange
        var account = Accounts.Add(Email, Password);
        var (previous, token) = SeedSession(account.Id);
        ExchangeNow(previous, token);

        // Act
        await Login().ExecuteAsync(new LoginRequest(Email, Password), token);

        // Assert
        Assert.NotNull(previous.RevokedAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("token-que-ninguem-tem")]
    [InlineData("%%%;=\"\0 é 🙂")]
    [InlineData("\uD800")]
    public async Task Cookie_com_qualquer_conteudo_nao_atrapalha_o_login(string? cookie)
    {
        // Arrange
        var account = Accounts.Add(Email, Password);
        var (other, _) = SeedSession(account.Id);

        // Act
        var response = await Login().ExecuteAsync(new LoginRequest(Email, Password), cookie);

        // Assert
        Assert.Equal(200, response.StatusCode);
        Assert.Null(other.RevokedAt);
    }

    // RN-23

    [Fact]
    public async Task A_sessao_e_aberta_com_o_carimbo_lido_na_conferencia()
    {
        // Arrange
        var account = Accounts.Add(Email, Password);

        // Act
        await Login().ExecuteAsync(new LoginRequest(Email, Password), null);

        // Assert
        Assert.Equal([account.CredentialStamp], Sessions.ReceivedStamps);
    }

    [Fact]
    public async Task Abertura_recusada_responde_o_401_comum_sem_encerrar_a_sessao_do_cookie()
    {
        // Arrange
        var account = Accounts.Add(Email, Password);
        var (session, token) = SeedSession(account.Id);
        Sessions.RefusesToOpen = true;

        // Act
        var response = await Login().ExecuteAsync(new LoginRequest(Email, Password), token);

        // Assert
        AssertError(response, 401, Refused);
        Assert.Null(response.LogDetail);
        Assert.Null(session.RevokedAt);
        Assert.Equal(["accounts.Authenticate", "sessions.Add"], Journal);
        var entry = Assert.Single(Logs);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal($"Login recusado: a senha da conta {account.Id} mudou durante a entrada.", entry.Message);
        AssertDoesNotContain(entry.Text, Email, Password, token, account.CredentialStamp!);
    }

    // RN-20

    [Fact]
    public async Task Login_certo_vai_para_o_log_com_o_id_e_sem_dado_da_pessoa()
    {
        // Arrange
        var account = Accounts.Add(Email, Password);

        // Act
        var response = await Login().ExecuteAsync(new LoginRequest(Email, Password), null);

        // Assert
        var entry = Assert.Single(Logs);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains("Login certo", entry.Message);
        Assert.Contains(account.Id.ToString(), entry.Message);
        AssertDoesNotContain(
            entry.Text, Email, Password, response.Data!.Body.AccessToken, response.Data.Cookie.Token);
    }

    private static void AssertError(ApiResponse<AuthResult> response, int status, string message, params string[] fields)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.False(response.Success);
        Assert.Equal(message, response.Message);
        Assert.Equal(fields, response.Fields);
        Assert.Null(response.Data);
    }
}
