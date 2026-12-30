using Microsoft.Extensions.Logging;
using Rende.Auth.Application.Common;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Domain.ValueObjects;

namespace Rende.Auth.Application.Tests.UseCases;

// Os textos aparecem por extenso, e não pelas constantes: mudar um deles precisa quebrar o teste.
public sealed class RegisterUseCaseTests : UseCaseTestBase
{
    private const string Closed = "O cadastro de novas contas está fechado no momento.";

    [Fact]
    public async Task Cadastro_cria_a_conta_abre_a_sessao_e_responde_201()
    {
        // Arrange
        var request = new RegisterRequest($"  {Email}  ", Password);

        // Act
        var response = await Register().ExecuteAsync(request, null);

        // Assert
        Assert.Equal(201, response.StatusCode);
        Assert.True(response.Success);
        Assert.Null(response.Message);
        Assert.Empty(response.Fields);
        var account = Assert.Single(Accounts.All).Account;
        Assert.Equal((account.Id, Email), (response.Data!.Body.User.Id, response.Data.Body.User.Email));
        Assert.StartsWith("acesso-", response.Data.Body.AccessToken);
        Assert.Equal(Start + AccessTokenLifetime, response.Data.Body.ExpiresAt);
        var session = Assert.Single(Sessions.All);
        Assert.Equal(account.Id, session.UserId);
        Assert.Equal(
            RefreshTokenSecret.HashOf(response.Data.Cookie.Token), Assert.Single(session.Tokens).TokenHash);
        Assert.Equal(Start + SessionRules.IdleLifetime, response.Data.Cookie.ExpiresAt);
    }

    // RN-03

    [Theory]
    [InlineData(null, null)]
    [InlineData("sem-arroba", "curta")]
    [InlineData(Email, Password)]
    [InlineData("outra@example.com", Password)]
    public async Task Cadastro_fechado_responde_403_antes_de_conferir_o_e_mail_e_a_senha(string? email, string? password)
    {
        // Arrange
        var account = Accounts.Add(Email, Password);
        var (session, token) = SeedSession(account.Id);

        // Act
        var response = await Register(enabled: false).ExecuteAsync(new RegisterRequest(email, password), token);

        // Assert
        AssertError(response, 403, Closed);
        Assert.Empty(Journal);
        Assert.Null(session.RevokedAt);
    }

    // RN-01

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task E_mail_nao_informado_responde_400(string? email)
    {
        // Arrange
        var request = new RegisterRequest(email, Password);

        // Act
        var response = await Register().ExecuteAsync(request, null);

        // Assert
        AssertError(response, 400, "Informe o e-mail.", "email");
        Assert.Empty(Journal);
    }

    [Fact]
    public async Task E_mail_malformado_responde_400()
    {
        // Arrange
        var request = new RegisterRequest("pessoa.example.com", Password);

        // Act
        var response = await Register().ExecuteAsync(request, null);

        // Assert
        AssertError(response, 400, "Confira o e-mail: ele precisa ser parecido com nome@exemplo.com.", "email");
        Assert.Empty(Journal);
    }

    [Theory]
    [InlineData(null, "Informe o e-mail.")]
    [InlineData("sem-arroba", "Confira o e-mail: ele precisa ser parecido com nome@exemplo.com.")]
    public async Task O_e_mail_e_conferido_antes_da_senha(string? email, string expected)
    {
        // Arrange
        var request = new RegisterRequest(email, null);

        // Act
        var response = await Register().ExecuteAsync(request, null);

        // Assert
        AssertError(response, 400, expected, "email");
    }

    // RN-02

    [Theory]
    [InlineData(null, "Informe a senha.")]
    [InlineData("", "Informe a senha.")]
    [InlineData("                    ", "Informe a senha.")]
    [InlineData("14 caracteres!", "A senha precisa ter pelo menos 15 caracteres.")]
    [InlineData("pessoa@EXAMPLE.com", "A senha não pode ser igual ao e-mail.")]
    [InlineData(ListedPassword, "Esta senha é muito comum. Escolha outra.")]
    public async Task Senha_recusada_responde_400_com_o_texto_do_caso_e_nao_cria_conta(string? password, string expected)
    {
        // Arrange
        var request = new RegisterRequest(Email, password);

        // Act
        var response = await Register().ExecuteAsync(request, null);

        // Assert
        AssertError(response, 400, expected, "password");
        Assert.Empty(Journal);
    }

    [Fact]
    public async Task Senha_de_129_caracteres_responde_400()
    {
        // Arrange
        var request = new RegisterRequest(Email, new string('k', 129));

        // Act
        var response = await Register().ExecuteAsync(request, null);

        // Assert
        AssertError(response, 400, "A senha pode ter no máximo 128 caracteres.", "password");
    }

    [Fact]
    public async Task E_mail_ja_cadastrado_responde_409_e_nao_encerra_nada()
    {
        // Arrange
        var account = Accounts.Add(Email, Password);
        var (session, token) = SeedSession(account.Id);

        // Act
        var response = await Register().ExecuteAsync(new RegisterRequest("pessoa@example.com", Password), token);

        // Assert
        AssertError(response, 409, "Já existe uma conta com este e-mail. Entre com a sua senha.", "email");
        Assert.Equal(["accounts.Create"], Journal);
        Assert.Null(session.RevokedAt);
        Assert.Empty(Logs);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("curta")]
    public async Task Cadastro_recusado_por_dado_invalido_nao_encerra_a_sessao_do_cookie(string? password)
    {
        // Arrange
        var (session, token) = SeedSession(Guid.NewGuid());

        // Act
        await Register().ExecuteAsync(new RegisterRequest(Email, password), token);

        // Assert
        Assert.Null(session.RevokedAt);
    }

    // RN-11

    [Fact]
    public async Task Cadastro_certo_cria_a_sessao_nova_antes_de_revogar_a_do_cookie()
    {
        // Arrange
        var (previous, token) = SeedSession(Guid.NewGuid());

        // Act
        await Register().ExecuteAsync(new RegisterRequest(Email, Password), token);

        // Assert
        Assert.Equal(["accounts.Create", "sessions.Add", "sessions.Change"], Journal);
        Assert.Equal(Start, previous.RevokedAt);
        Assert.Null(Assert.Single(Sessions.All, s => s != previous).RevokedAt);
    }

    [Fact]
    public async Task Cadastro_com_um_token_ja_trocado_no_cookie_encerra_a_sessao_dele()
    {
        // Arrange
        var (previous, token) = SeedSession(Guid.NewGuid());
        ExchangeNow(previous, token);

        // Act
        await Register().ExecuteAsync(new RegisterRequest(Email, Password), token);

        // Assert
        Assert.NotNull(previous.RevokedAt);
    }

    // RN-23: alguém entrou e trocou a senha entre a criação da conta e a da sessão.

    [Fact]
    public async Task Abertura_recusada_responde_409_de_e_mail_ja_cadastrado_sem_encerrar_a_sessao_do_cookie()
    {
        // Arrange
        var (session, token) = SeedSession(Guid.NewGuid());
        Sessions.RefusesToOpen = true;

        // Act
        var response = await Register().ExecuteAsync(new RegisterRequest(Email, Password), token);

        // Assert
        AssertError(response, 409, "Já existe uma conta com este e-mail. Entre com a sua senha.", "email");
        Assert.Null(session.RevokedAt);
        Assert.Equal(["accounts.Create", "sessions.Add"], Journal);
        var account = Assert.Single(Accounts.All).Account;
        Assert.Equal([account.CredentialStamp], Sessions.ReceivedStamps);
        // A conta foi mesmo criada.
        Assert.Equal($"Conta {account.Id} criada.", Assert.Single(Logs).Message);
    }

    // RN-20

    [Fact]
    public async Task Conta_criada_vai_para_o_log_com_o_id_e_sem_dado_da_pessoa()
    {
        // Arrange
        var request = new RegisterRequest(Email, Password);

        // Act
        var response = await Register().ExecuteAsync(request, null);

        // Assert
        var entry = Assert.Single(Logs);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains("criada", entry.Message);
        Assert.Contains(response.Data!.Body.User.Id.ToString(), entry.Message);
        AssertDoesNotContain(
            entry.Text, Email, Password, response.Data.Body.AccessToken, response.Data.Cookie.Token);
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
