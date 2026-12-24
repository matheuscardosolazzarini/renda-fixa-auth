using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Rende.Auth.Application.Tokens;

namespace Rende.Auth.Infrastructure.Tests.Security;

public sealed class AccessTokenIssuerTests : SigningKeyTestBase
{
    // Com fração de segundo, para o token provar que grava segundos inteiros.
    private static readonly DateTimeOffset Now = new(2026, 1, 10, 12, 0, 0, 999, TimeSpan.Zero);

    private readonly Guid _userId = Guid.NewGuid();

    public AccessTokenIssuerTests() => WriteKeyFile(NewPrivateKeyPem());

    // RN-06: o que vai no token

    [Fact]
    public void Cabecalho_leva_exatamente_alg_typ_e_kid()
    {
        // Arrange
        var provider = BuildProvider();
        var kid = Assert.Single(provider.GetRequiredService<IPublicKeySource>().PublicKeys).Kid;

        // Act
        var token = Issue(provider);

        // Assert
        var header = DecodePart(token.Value, 0);
        Assert.Equal(["alg", "kid", "typ"], PropertyNames(header));
        Assert.Equal("ES256", header.GetProperty("alg").GetString());
        Assert.Equal("at+jwt", header.GetProperty("typ").GetString());
        Assert.Equal(kid, header.GetProperty("kid").GetString());
    }

    [Fact]
    public void Conteudo_leva_exatamente_iss_aud_sub_jti_iat_e_exp()
    {
        // Arrange
        var provider = BuildProvider(clock: new TimeProviderStub(Now));

        // Act
        var token = Issue(provider);

        // Assert
        var payload = DecodePart(token.Value, 1);
        Assert.Equal(["aud", "exp", "iat", "iss", "jti", "sub"], PropertyNames(payload));
        Assert.Equal(Issuer, payload.GetProperty("iss").GetString());
        Assert.Equal(Audience, payload.GetProperty("aud").GetString());
        Assert.Equal(_userId.ToString(), payload.GetProperty("sub").GetString());
        Assert.True(Guid.TryParse(payload.GetProperty("jti").GetString(), out _));
    }

    [Fact]
    public void Vale_15_minutos_contados_em_segundos_inteiros()
    {
        // Arrange
        var provider = BuildProvider(clock: new TimeProviderStub(Now));

        // Act
        var token = Issue(provider);

        // Assert
        var payload = DecodePart(token.Value, 1);
        var issuedAt = payload.GetProperty("iat").GetInt64();
        var expires = payload.GetProperty("exp").GetInt64();
        Assert.Equal(Now.ToUnixTimeSeconds(), issuedAt);
        Assert.Equal(900, expires - issuedAt);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(expires), token.ExpiresAt);
        Assert.Equal(TimeSpan.Zero, token.ExpiresAt.Offset);
    }

    [Fact]
    public void Cada_token_tem_um_jti_proprio()
    {
        // Arrange
        var provider = BuildProvider(clock: new TimeProviderStub(Now));

        // Act
        var first = Issue(provider);
        var second = Issue(provider);

        // Assert
        Assert.NotEqual(
            DecodePart(first.Value, 1).GetProperty("jti").GetString(),
            DecodePart(second.Value, 1).GetProperty("jti").GetString());
    }

    [Fact]
    public void O_token_emitido_nao_aparece_no_ToString()
    {
        // Arrange
        var provider = BuildProvider();

        // Act
        var token = Issue(provider);

        // Assert
        Assert.DoesNotContain(token.Value, token.ToString());
    }

    // RN-06 e RN-07: validação como a da API, só com o JWKS publicado

    [Fact]
    public async Task Token_emitido_vale_para_quem_so_tem_o_JWKS()
    {
        // Arrange
        var provider = BuildProvider();
        var token = Issue(provider);

        // Act
        var result = await ValidateAsync(token.Value, provider);

        // Assert
        Assert.True(result.IsValid, result.Exception?.Message);
        Assert.Equal(_userId.ToString(), result.ClaimsIdentity.FindFirst("sub")?.Value);
    }

    [Fact]
    public async Task Token_com_o_conteudo_alterado_e_recusado()
    {
        // Arrange
        var provider = BuildProvider();
        var parts = Issue(provider).Value.Split('.');
        var payload = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(parts[1]))
            .Replace(_userId.ToString(), Guid.NewGuid().ToString());
        var altered = $"{parts[0]}.{Encode(payload)}.{parts[2]}";

        // Act
        var result = await ValidateAsync(altered, provider);

        // Assert
        Assert.False(result.IsValid);
        Assert.IsAssignableFrom<SecurityTokenInvalidSignatureException>(result.Exception);
    }

    [Fact]
    public async Task Token_de_outro_emissor_e_recusado()
    {
        // Arrange
        var trusted = BuildProvider();
        var token = Issue(BuildProvider(issuer: "outro-emissor"));

        // Act
        var result = await ValidateAsync(token.Value, trusted);

        // Assert
        Assert.False(result.IsValid);
        Assert.IsType<SecurityTokenInvalidIssuerException>(result.Exception);
    }

    [Fact]
    public async Task Token_de_outra_audiencia_e_recusado()
    {
        // Arrange
        var trusted = BuildProvider();
        var token = Issue(BuildProvider(audience: "outra-audiencia"));

        // Act
        var result = await ValidateAsync(token.Value, trusted);

        // Assert
        Assert.False(result.IsValid);
        Assert.IsType<SecurityTokenInvalidAudienceException>(result.Exception);
    }

    [Fact]
    public async Task Token_de_outra_chave_e_recusado()
    {
        // Arrange
        var trusted = BuildProvider();
        var other = WriteKeyFile(NewPrivateKeyPem(), Path.Combine(Folder, "other.pem"));
        var token = Issue(BuildProvider(other));

        // Act
        var result = await ValidateAsync(token.Value, trusted);

        // Assert
        Assert.False(result.IsValid);
        Assert.IsAssignableFrom<SecurityTokenInvalidSignatureException>(result.Exception);
    }

    [Fact]
    public async Task Token_sem_assinatura_com_alg_none_e_recusado()
    {
        // Arrange
        var provider = BuildProvider();
        var parts = Issue(provider).Value.Split('.');
        var header = Encode("""{"alg":"none","typ":"at+jwt"}""");

        // Act
        var result = await ValidateAsync($"{header}.{parts[1]}.", provider);

        // Assert
        Assert.False(result.IsValid);
        Assert.IsAssignableFrom<SecurityTokenInvalidSignatureException>(result.Exception);
    }

    [Fact]
    public async Task Token_HS256_assinado_com_a_chave_publica_e_recusado()
    {
        // Arrange
        var provider = BuildProvider();
        var jwk = Assert.Single(provider.GetRequiredService<IPublicKeySource>().PublicKeys);
        var parts = Issue(provider).Value.Split('.');
        var header = Encode($$"""{"alg":"HS256","typ":"at+jwt","kid":"{{jwk.Kid}}"}""");

        using var publicKey = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = Base64Url.DecodeFromChars(jwk.X), Y = Base64Url.DecodeFromChars(jwk.Y) },
        });
        var secret = Encoding.ASCII.GetBytes(publicKey.ExportSubjectPublicKeyInfoPem());
        var signature = HMACSHA256.HashData(secret, Encoding.ASCII.GetBytes($"{header}.{parts[1]}"));

        // Act
        var result = await ValidateAsync($"{header}.{parts[1]}.{Base64Url.EncodeToString(signature)}", provider);

        // Assert
        Assert.False(result.IsValid);
        Assert.IsAssignableFrom<SecurityTokenInvalidSignatureException>(result.Exception);
    }

    // Sem tolerância de relógio. No segundo exato do exp a biblioteca ainda aceita, daí a folga de um minuto.
    [Theory]
    [InlineData(14, true)]
    [InlineData(16, false)]
    public async Task Token_vale_por_15_minutos_sem_tolerancia_de_relogio(int minutesAgo, bool expected)
    {
        // Arrange
        var issuedAt = TimeProvider.System.GetUtcNow() - TimeSpan.FromMinutes(minutesAgo);
        var provider = BuildProvider(clock: new TimeProviderStub(issuedAt));
        var token = Issue(provider);

        // Act
        var result = await ValidateAsync(token.Value, provider);

        // Assert
        Assert.Equal(expected, result.IsValid);
        if (!expected)
        {
            Assert.IsType<SecurityTokenExpiredException>(result.Exception);
        }
    }

    // A chave é uma só e atende pedidos simultâneos.
    [Fact]
    public async Task Muitas_emissoes_em_paralelo_saem_todas_validas()
    {
        // Arrange
        const int total = 2_000;
        var provider = BuildProvider();
        var issuer = provider.GetRequiredService<IAccessTokenIssuer>();
        var tokens = new ConcurrentBag<string>();

        // Act
        Parallel.For(
            0,
            total,
            new ParallelOptions { MaxDegreeOfParallelism = 32 },
            _ => tokens.Add(issuer.Issue(_userId).Value));

        // Assert
        Assert.Equal(total, tokens.Distinct().Count());
        var parameters = ValidationParameters(provider);
        var handler = new JsonWebTokenHandler();
        foreach (var token in tokens)
        {
            var result = await handler.ValidateTokenAsync(token, parameters);
            Assert.True(result.IsValid, result.Exception?.Message);
        }
    }

    private AccessToken Issue(ServiceProvider provider) =>
        provider.GetRequiredService<IAccessTokenIssuer>().Issue(_userId);

    private static Task<TokenValidationResult> ValidateAsync(string token, ServiceProvider trusted) =>
        new JsonWebTokenHandler().ValidateTokenAsync(token, ValidationParameters(trusted));

    // Só o documento publicado, como a API o receberia: nada da chave do serviço.
    private static TokenValidationParameters ValidationParameters(ServiceProvider provider)
    {
        var document = JsonSerializer.Serialize(
            new { keys = provider.GetRequiredService<IPublicKeySource>().PublicKeys });

        return new TokenValidationParameters
        {
            IssuerSigningKeys = new JsonWebKeySet(document).GetSigningKeys(),
            ValidIssuer = Issuer,
            ValidAudience = Audience,
            ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
            ValidTypes = ["at+jwt"],
            ClockSkew = TimeSpan.Zero,
        };
    }

    private static JsonElement DecodePart(string token, int index)
    {
        using var document = JsonDocument.Parse(Base64Url.DecodeFromChars(token.Split('.')[index]));
        return document.RootElement.Clone();
    }

    private static IEnumerable<string> PropertyNames(JsonElement element) =>
        element.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal);

    private static string Encode(string json) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(json));

    private sealed class TimeProviderStub(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
