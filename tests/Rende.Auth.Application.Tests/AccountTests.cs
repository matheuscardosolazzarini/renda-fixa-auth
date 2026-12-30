using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.UseCases;

namespace Rende.Auth.Application.Tests;

public sealed class AccountTests
{
    [Fact]
    public void ToString_da_conta_mostra_so_o_id()
    {
        // Arrange
        var account = new Account(Guid.NewGuid(), "pessoa@example.com", true, "carimbo-de-teste");

        // Act
        var text = account.ToString();

        // Assert
        Assert.Equal($"Account {{ Id = {account.Id} }}", text);
    }

    [Fact]
    public void ToString_da_conferencia_de_senha_nao_mostra_o_carimbo()
    {
        // Arrange
        var check = new PasswordCheck(true, "carimbo-de-teste");

        // Act
        var text = check.ToString();

        // Assert
        Assert.DoesNotContain("carimbo-de-teste", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ToString_do_hash_de_senha_nao_mostra_o_hash()
    {
        // Arrange
        var hash = new PasswordHash("hash-de-teste");

        // Act
        var text = hash.ToString();

        // Assert
        Assert.DoesNotContain("hash-de-teste", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ToString_do_pedido_de_troca_nao_mostra_as_senhas()
    {
        // Arrange
        var request = new ChangePasswordRequest("senha-atual-de-teste", "senha-nova-de-teste");

        // Act
        var text = request.ToString()!;

        // Assert
        Assert.DoesNotContain("senha-atual-de-teste", text, StringComparison.Ordinal);
        Assert.DoesNotContain("senha-nova-de-teste", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ToString_da_conta_de_demonstracao_nao_mostra_o_e_mail()
    {
        // Arrange
        Assert.True(EmailAddress.TryCreate("pessoa@example.com", out var email));
        var options = new DemoAccountOptions(email);

        // Act
        var text = options.ToString();

        // Assert
        Assert.DoesNotContain("pessoa@example.com", text, StringComparison.OrdinalIgnoreCase);
    }
}
