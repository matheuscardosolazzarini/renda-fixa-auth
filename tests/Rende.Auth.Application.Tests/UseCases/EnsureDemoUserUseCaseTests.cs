using Microsoft.Extensions.Logging;

namespace Rende.Auth.Application.Tests.UseCases;

// RN-16. O caso de uso não recebe Registration:Enabled: a conta é criada com o cadastro fechado.
public sealed class EnsureDemoUserUseCaseTests : UseCaseTestBase
{
    [Fact]
    public async Task Cria_a_conta_sem_abrir_sessao()
    {
        // Arrange
        var email = $"  {Email}  ";

        // Act
        var response = await EnsureDemoUser().ExecuteAsync(email, Password);

        // Assert
        Assert.True(response.Success);
        Assert.Equal(204, response.StatusCode);
        Assert.Equal((Email, Password), Assert.Single(Accounts.All.Select(a => (a.Account.Email, a.Password))));
        Assert.Equal(["accounts.Create"], Journal);
    }

    [Fact]
    public async Task E_mail_que_ja_tem_conta_nao_muda_nada()
    {
        // Arrange
        var account = Accounts.Add(Email, Password);

        // Act
        var response = await EnsureDemoUser().ExecuteAsync("pessoa@example.com", WrongPassword);

        // Assert
        Assert.True(response.Success);
        Assert.Equal((account, Password), Assert.Single(Accounts.All));
        Assert.Equal(["accounts.Create"], Journal);
    }

    [Fact]
    public async Task Cada_partida_deixa_um_warning_sem_o_e_mail_nem_a_senha()
    {
        // Arrange
        await EnsureDemoUser().ExecuteAsync(Email, Password);
        var created = Logs.ToList();
        Logs.Clear();

        // Act
        await EnsureDemoUser().ExecuteAsync(Email, Password);

        // Assert
        Assert.Single(created, e => e.Level == LogLevel.Warning);
        Assert.Single(Logs, e => e.Level == LogLevel.Warning);
        Assert.All(created.Concat(Logs), e => AssertDoesNotContain(e.Text, Email, Password));
    }

    [Fact]
    public async Task Conta_criada_vai_para_o_log_com_o_id_so_na_primeira_vez()
    {
        // Arrange
        await EnsureDemoUser().ExecuteAsync(Email, Password);
        var id = Assert.Single(Accounts.All).Account.Id.ToString();
        var first = Logs.ToList();
        Logs.Clear();

        // Act
        await EnsureDemoUser().ExecuteAsync(Email, Password);

        // Assert
        var entry = Assert.Single(first, e => e.Level == LogLevel.Information);
        Assert.Contains("criada", entry.Message);
        Assert.Contains(id, entry.Message);
        Assert.DoesNotContain(Logs, e => e.Level == LogLevel.Information);
    }

    [Theory]
    [InlineData(null, "Informe o e-mail.")]
    [InlineData("demo.example.com", "Confira o e-mail: ele precisa ser parecido com nome@exemplo.com.")]
    public async Task E_mail_fora_da_regra_e_recusado(string? email, string expected)
    {
        // Arrange
        var password = Password;

        // Act
        var response = await EnsureDemoUser().ExecuteAsync(email, password);

        // Assert
        Assert.Equal((400, expected), (response.StatusCode, response.Message));
        Assert.Equal(["email"], response.Fields);
        Assert.Empty(Journal);
        Assert.Empty(Logs);
    }

    [Theory]
    [InlineData(null, "Informe a senha.")]
    [InlineData("curta", "A senha precisa ter pelo menos 15 caracteres.")]
    [InlineData(ListedPassword, "Esta senha é muito comum. Escolha outra.")]
    [InlineData(Email, "A senha não pode ser igual ao e-mail.")]
    public async Task Senha_fora_da_regra_e_recusada(string? password, string expected)
    {
        // Arrange
        var email = Email;

        // Act
        var response = await EnsureDemoUser().ExecuteAsync(email, password);

        // Assert
        Assert.Equal((400, expected), (response.StatusCode, response.Message));
        Assert.Equal(["password"], response.Fields);
        Assert.Empty(Journal);
        Assert.Empty(Logs);
    }

    [Fact]
    public async Task Senha_longa_demais_e_recusada()
    {
        // Arrange
        var password = new string('k', 129);

        // Act
        var response = await EnsureDemoUser().ExecuteAsync(Email, password);

        // Assert
        Assert.Equal((400, "A senha pode ter no máximo 128 caracteres."), (response.StatusCode, response.Message));
        Assert.Equal(["password"], response.Fields);
        Assert.Empty(Journal);
    }
}
