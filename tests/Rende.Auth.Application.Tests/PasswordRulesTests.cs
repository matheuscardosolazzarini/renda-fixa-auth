using System.Text;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Passwords;

namespace Rende.Auth.Application.Tests;

// Os textos aparecem aqui por extenso, e não pelas constantes: mudar um deles precisa quebrar o teste.
public class PasswordRulesTests
{
    private const string Missing = "Informe a senha.";
    private const string TooShort = "A senha precisa ter pelo menos 15 caracteres.";
    private const string TooLong = "A senha pode ter no máximo 128 caracteres.";
    private const string SameAsEmail = "A senha não pode ser igual ao e-mail.";
    private const string Common = "Esta senha é muito comum. Escolha outra.";

    // Uma senha da lista que a própria spec cita.
    private const string ListedPassword = "iloveyouiloveyou";

    private static readonly PasswordRules Rules = new(CommonPasswords.Load());
    private static readonly EmailAddress Email = EmailFrom("Pessoa.Teste@example.com");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("                    ")]
    public void Senha_vazia_ou_so_de_espacos_conta_como_nao_informada(string? password)
    {
        // Arrange
        var email = Email;

        // Act
        var problem = Rules.FindProblem(password, email);

        // Assert
        Assert.Equal(Missing, problem);
    }

    [Theory]
    [InlineData(1, TooShort)]
    [InlineData(14, TooShort)]
    [InlineData(15, null)]
    [InlineData(128, null)]
    [InlineData(129, TooLong)]
    public void Senha_tem_de_15_a_128_caracteres(int length, string? expected)
    {
        // Arrange
        var password = PasswordOfLength(length);

        // Act
        var problem = Rules.FindProblem(password, Email);

        // Assert
        Assert.Equal(expected, problem);
    }

    [Theory]
    [InlineData(14, TooShort)]
    [InlineData(15, null)]
    [InlineData(128, null)]
    [InlineData(129, TooLong)]
    public void Emoji_conta_como_um_caractere(int length, string? expected)
    {
        // Arrange
        var password = string.Concat(Enumerable.Repeat("😀", length));

        // Act
        var problem = Rules.FindProblem(password, Email);

        // Assert
        Assert.Equal(expected, problem);
    }

    [Theory]
    [InlineData("gramposemcorrercedinho")]
    [InlineData("  treze letras  ")]
    [InlineData(" cafecomleite  ")]
    public void Senha_so_de_minusculas_e_aceita_e_os_espacos_das_pontas_contam(string password)
    {
        // Arrange
        var email = Email;

        // Act
        var problem = Rules.FindProblem(password, email);

        // Assert
        Assert.Null(problem);
    }

    [Theory]
    [InlineData("Pessoa.Teste@example.com")]
    [InlineData("pessoa.teste@EXAMPLE.COM")]
    public void Senha_igual_ao_email_e_recusada_sem_diferenciar_maiusculas(string password)
    {
        // Arrange
        var email = Email;

        // Act
        var problem = Rules.FindProblem(password, email);

        // Assert
        Assert.Equal(SameAsEmail, problem);
    }

    [Theory]
    [InlineData("Pessoa.Teste@example.com1")]
    [InlineData(" Pessoa.Teste@example.com")]
    public void Senha_que_so_contem_o_email_e_aceita(string password)
    {
        // Arrange
        var email = Email;

        // Act
        var problem = Rules.FindProblem(password, email);

        // Assert
        Assert.Null(problem);
    }

    [Fact]
    public void Sem_email_valido_a_comparacao_com_ele_nao_roda()
    {
        // Arrange
        const string password = "pessoa.teste@example";

        // Act
        var problem = Rules.FindProblem(password, null);

        // Assert
        Assert.Null(problem);
    }

    [Theory]
    [InlineData(ListedPassword)]
    [InlineData("ILoveYouILoveYou")]
    public void Senha_da_lista_de_comuns_e_recusada_sem_diferenciar_maiusculas(string password)
    {
        // Arrange
        var email = Email;

        // Act
        var problem = Rules.FindProblem(password, email);

        // Assert
        Assert.Equal(Common, problem);
    }

    [Theory]
    [InlineData(ListedPassword + "-gramposemcorrer")]
    [InlineData("gramposemcorrer-" + ListedPassword)]
    [InlineData(ListedPassword + " ")]
    public void Senha_que_so_contem_uma_da_lista_e_aceita(string password)
    {
        // Arrange
        var email = Email;

        // Act
        var problem = Rules.FindProblem(password, email);

        // Assert
        Assert.Null(problem);
    }

    [Fact]
    public void A_senha_de_demonstracao_passa_pelas_regras()
    {
        // Arrange
        var email = EmailFrom("demo@example.com");

        // Act
        var problem = Rules.FindProblem("rende-demonstracao", email);

        // Assert
        Assert.Null(problem);
    }

    [Fact]
    public void Senha_so_de_espacos_longa_demais_conta_como_nao_informada()
    {
        // Arrange
        var password = new string(' ', 129);

        // Act
        var problem = Rules.FindProblem(password, Email);

        // Assert
        Assert.Equal(Missing, problem);
    }

    [Fact]
    public void Senha_curta_vem_antes_de_igual_ao_email_e_de_comum()
    {
        // Arrange
        var rules = RulesWithList("a@b.co");
        var email = EmailFrom("a@b.co");

        // Act
        var problem = rules.FindProblem("a@b.co", email);

        // Assert
        Assert.Equal(TooShort, problem);
    }

    [Fact]
    public void Senha_longa_vem_antes_de_igual_ao_email_e_de_comum()
    {
        // Arrange
        var address = new string('a', 117) + "@example.com";
        var rules = RulesWithList(address);
        var email = EmailFrom(address);

        // Act
        var problem = rules.FindProblem(address, email);

        // Assert
        Assert.Equal(TooLong, problem);
    }

    [Fact]
    public void Igual_ao_email_vem_antes_de_comum()
    {
        // Arrange
        var rules = RulesWithList("pessoa.teste@example.com");

        // Act
        var problem = rules.FindProblem("pessoa.teste@example.com", Email);

        // Assert
        Assert.Equal(SameAsEmail, problem);
    }

    private static string PasswordOfLength(int length) =>
        string.Concat(Enumerable.Repeat("Qz7#", length))[..length];

    private static PasswordRules RulesWithList(string listed) =>
        new(CommonPasswords.Read(new MemoryStream(Encoding.UTF8.GetBytes(listed + "\n"))));

    private static EmailAddress EmailFrom(string value) =>
        EmailAddress.TryCreate(value, out var email)
            ? email
            : throw new InvalidOperationException("E-mail de teste inválido.");
}
