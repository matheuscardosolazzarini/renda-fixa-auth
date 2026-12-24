using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Rende.Auth.Application.Sessions;

namespace Rende.Auth.Application.Tests;

public class RefreshTokenSecretTests
{
    [Fact]
    public void Token_gerado_tem_32_bytes_em_base64url()
    {
        // Arrange
        const int encodedLength = 43;

        // Act
        var secret = RefreshTokenSecret.Generate();

        // Assert
        Assert.Equal(encodedLength, secret.Value.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", secret.Value);
        Assert.Equal(32, Base64Url.DecodeFromChars(secret.Value).Length);
    }

    [Fact]
    public void Tokens_gerados_nao_se_repetem()
    {
        // Arrange
        const int count = 1000;

        // Act
        var values = Enumerable.Range(0, count).Select(_ => RefreshTokenSecret.Generate().Value).ToHashSet();

        // Assert
        Assert.Equal(count, values.Count);
    }

    [Fact]
    public void Hash_do_token_gerado_e_o_sha256_do_texto_dele()
    {
        // Arrange
        var secret = RefreshTokenSecret.Generate();

        // Act
        var received = RefreshTokenSecret.HashOf(secret.Value);

        // Assert
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(secret.Value)), secret.Hash);
        Assert.Equal(secret.Hash, received);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("não é ASCII 😀")]
    [InlineData("\0")]
    [InlineData("isto!não@é#base64url==+/")]
    public void Cookie_com_qualquer_conteudo_tem_um_hash_de_32_bytes(string cookie)
    {
        // Arrange
        var received = cookie;

        // Act
        var hash = RefreshTokenSecret.HashOf(received);

        // Assert
        Assert.Equal(32, hash.Length);
    }

    [Fact]
    public void Cookie_com_surrogate_solto_ou_enorme_tem_um_hash_de_32_bytes()
    {
        // Arrange
        // Montados aqui porque um atributo do xUnit não leva um surrogate solto intacto.
        var loneSurrogate = new string('\ud800', 3);
        var huge = new string('a', 1_000_000);

        // Act
        var hashes = new[] { RefreshTokenSecret.HashOf(loneSurrogate), RefreshTokenSecret.HashOf(huge) };

        // Assert
        Assert.All(hashes, hash => Assert.Equal(32, hash.Length));
    }

    [Fact]
    public void O_texto_do_tipo_nao_mostra_o_token()
    {
        // Arrange
        var secret = RefreshTokenSecret.Generate();

        // Act
        var text = secret.ToString();

        // Assert
        Assert.NotEmpty(secret.Value);
        Assert.DoesNotContain(secret.Value, text);
    }
}
