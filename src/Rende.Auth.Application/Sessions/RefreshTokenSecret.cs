using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Rende.Auth.Application.Sessions;

// Token de renovação em claro, para a resposta que o entrega; o banco só recebe o Hash.
// É classe, e não record, porque o ToString gerado de um record imprimiria o token.
public sealed class RefreshTokenSecret
{
    private const int SizeInBytes = 32;

    private RefreshTokenSecret(string value)
    {
        Value = value;
        Hash = HashOf(value);
    }

    public string Value { get; }

    public byte[] Hash { get; }

    public static RefreshTokenSecret Generate() =>
        new(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(SizeInBytes)));

    // O hash é do texto, sem decodificar o base64url: assim qualquer cookie recebido tem hash, e o que não for um
    // token nosso só não é achado. SHA-256 sem sal basta, porque o token tem 256 bits de acaso.
    public static byte[] HashOf(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
