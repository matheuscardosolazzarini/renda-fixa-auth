using Rende.Auth.Application.Accounts;

namespace Rende.Auth.Application.Tests;

public class EmailAddressTests
{
    [Theory]
    [InlineData("pessoa@example.com")]
    [InlineData("d'avila@example.com")]
    [InlineData("pessoa+rende@example.com")]
    [InlineData("a@b.co")]
    [InlineData("Pessoa.Nome@Example.COM")]
    public void Email_valido_e_aceito_como_foi_digitado(string input)
    {
        // Arrange
        var value = input;

        // Act
        var accepted = EmailAddress.TryCreate(value, out var email);

        // Assert
        Assert.True(accepted);
        Assert.Equal(input, email!.Value);
    }

    [Theory]
    [InlineData("  Pessoa@Example.com  ")]
    [InlineData("\tPessoa@Example.com\r\n")]
    public void Espacos_das_pontas_sao_ignorados(string input)
    {
        // Arrange
        var value = input;

        // Act
        var accepted = EmailAddress.TryCreate(value, out var email);

        // Assert
        Assert.True(accepted);
        Assert.Equal("Pessoa@Example.com", email!.Value);
    }

    [Theory]
    [InlineData(254, true)]
    [InlineData(255, false)]
    public void Email_tem_no_maximo_254_caracteres(int length, bool expected)
    {
        // Arrange
        var value = EmailOfLength(length);

        // Act
        var accepted = EmailAddress.TryCreate(value, out _);

        // Assert
        Assert.Equal(expected, accepted);
    }

    [Fact]
    public void Espacos_das_pontas_nao_contam_no_tamanho()
    {
        // Arrange
        var value = $"  {EmailOfLength(254)}  ";

        // Act
        var accepted = EmailAddress.TryCreate(value, out var email);

        // Assert
        Assert.True(accepted);
        Assert.Equal(254, email!.Value.Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("pessoa.example.com")]
    [InlineData("pessoa@@example.com")]
    [InlineData("pessoa@outra@example.com")]
    [InlineData("@example.com")]
    [InlineData("pessoa@")]
    [InlineData("pessoa@example")]
    [InlineData("pessoa@.example.com")]
    [InlineData("pessoa@example.com.")]
    [InlineData("pessoa@.")]
    [InlineData("pes soa@example.com")]
    [InlineData("pessoá@example.com")]
    [InlineData("pessoa@exemplo\u0430.com")]
    [InlineData("pes\0soa@example.com")]
    [InlineData("pessoa@example.com\0")]
    [InlineData("pessoa\u007f@example.com")]
    public void Email_malformado_e_recusado(string? input)
    {
        // Arrange
        var value = input;

        // Act
        var accepted = EmailAddress.TryCreate(value, out var email);

        // Assert
        Assert.False(accepted);
        Assert.Null(email);
    }

    [Fact]
    public void Textos_do_email_sao_os_da_spec()
    {
        // Arrange
        const string missing = "Informe o e-mail.";
        const string invalid = "Confira o e-mail: ele precisa ser parecido com nome@exemplo.com.";

        // Act
        string[] texts = [EmailAddress.MissingMessage, EmailAddress.InvalidMessage];

        // Assert
        Assert.Equal([missing, invalid], texts);
    }

    private static string EmailOfLength(int length)
    {
        const string domain = "@example.com";

        return new string('a', length - domain.Length) + domain;
    }
}
