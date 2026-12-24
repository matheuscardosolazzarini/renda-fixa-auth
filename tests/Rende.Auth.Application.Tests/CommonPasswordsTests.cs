using System.Security.Cryptography;
using System.Text;
using Rende.Auth.Application.Passwords;

namespace Rende.Auth.Application.Tests;

public class CommonPasswordsTests
{
    private const string ResourceName = "Rende.Auth.Application.Passwords.common-passwords.txt";

    [Fact]
    public void A_lista_embutida_tem_3000_senhas()
    {
        // Arrange
        const int expected = 3000;

        // Act
        var passwords = CommonPasswords.Load();

        // Assert
        Assert.Equal(expected, passwords.Count);
    }

    // Equivale a `grep -v '^#' common-passwords.txt | sha256sum`: CRLF ou BOM no arquivo mudam o valor.
    [Fact]
    public void As_senhas_da_lista_embutida_tem_o_sha256_da_spec()
    {
        // Arrange
        var lines = EmbeddedText().Split('\n')[..^1];

        // Act
        var passwords = string.Concat(lines.Where(line => !line.StartsWith('#')).Select(line => line + "\n"));
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(passwords)));

        // Assert
        Assert.Equal("4e774b5198f215924a02b7f4443fe49469e927c3518b5c6e44ed4d3776ccf6e9", hash);
    }

    // A licença MIT das fontes exige que os avisos acompanhem a lista.
    [Theory]
    [InlineData("Copyright (c) 2018 Daniel Miessler")]
    [InlineData("Copyright (c) 2020 Ata Hakçıl")]
    [InlineData("The above copyright notice and this permission notice shall be included")]
    [InlineData("d3d6b5508b08e469e2e59560e6251b9f0fbf10f3")]
    public void O_cabecalho_da_lista_tem_os_avisos_a_licenca_e_a_fonte(string expected)
    {
        // Arrange
        var header = string.Join('\n', EmbeddedText().Split('\n').TakeWhile(line => line.StartsWith('#')));

        // Act
        var found = header.Contains(expected, StringComparison.Ordinal);

        // Assert
        Assert.True(found);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n\n\n")]
    [InlineData("# aviso\n# outro aviso\n")]
    public void Leitura_de_conteudo_sem_nenhuma_senha_falha(string content)
    {
        // Arrange
        using var stream = StreamOf(content);

        // Act
        var act = () => CommonPasswords.Read(stream);

        // Assert
        Assert.Throws<InvalidOperationException>(act);
    }

    [Fact]
    public void Leitura_de_recurso_ausente_falha()
    {
        // Arrange
        Stream? stream = null;

        // Act
        var act = () => CommonPasswords.Read(stream);

        // Assert
        Assert.Throws<InvalidOperationException>(act);
    }

    [Fact]
    public void Linhas_com_cerquilha_e_linhas_em_branco_ficam_de_fora()
    {
        // Arrange
        using var stream = StreamOf("# aviso\n\nsenha-da-lista-de-teste\n");

        // Act
        var passwords = CommonPasswords.Read(stream);

        // Assert
        Assert.Equal(1, passwords.Count);
        Assert.True(passwords.Contains("SENHA-da-lista-de-teste"));
        Assert.False(passwords.Contains("# aviso"));
        Assert.False(passwords.Contains(string.Empty));
    }

    private static MemoryStream StreamOf(string content) => new(Encoding.UTF8.GetBytes(content));

    private static string EmbeddedText()
    {
        using var stream = typeof(CommonPasswords).Assembly.GetManifestResourceStream(ResourceName);
        Assert.NotNull(stream);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);

        // GetString mantém o BOM, se houver.
        return Encoding.UTF8.GetString(copy.ToArray());
    }
}
