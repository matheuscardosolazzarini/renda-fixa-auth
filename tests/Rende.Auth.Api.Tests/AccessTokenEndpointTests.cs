using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-06 e RN-07: o token e a chave pública como a renda-fixa-api os recebe, só por HTTP.
public sealed class AccessTokenEndpointTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    private const string JwksPath = "/.well-known/jwks.json";

    [Fact]
    public async Task O_token_do_login_passa_so_com_a_chave_baixada_do_jwks()
    {
        // Arrange
        // A hora de verdade, em segundos inteiros, porque a biblioteca valida o token pelo relógio do sistema.
        Now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var id = await CreateAccountAsync();
        var data = (await ReadJsonAsync(await LoginAsync())).GetProperty("data");
        var accessToken = data.GetProperty("accessToken").GetString()!;
        var jwks = await Client.GetStringAsync(JwksPath, CancellationToken);

        // Act
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(accessToken, new TokenValidationParameters
        {
            IssuerSigningKeys = new JsonWebKeySet(jwks).GetSigningKeys(),
            ValidIssuer = "rende-auth",
            ValidAudience = "rende-api",
            ValidAlgorithms = ["ES256"],
            ValidTypes = ["at+jwt"],
            ClockSkew = TimeSpan.Zero,
        });

        // Assert
        Assert.True(result.IsValid, result.Exception?.Message);
        var token = Assert.IsType<JsonWebToken>(result.SecurityToken);
        Assert.Equal(id.ToString(), token.Subject);
        Assert.Equal(
            ["aud", "exp", "iat", "iss", "jti", "sub"],
            token.Claims.Select(claim => claim.Type).Order(StringComparer.Ordinal));
        Assert.Equal(Now.AddMinutes(15), data.GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Equal(token.ValidTo, data.GetProperty("expiresAt").GetDateTimeOffset().UtcDateTime);
    }

    [Fact]
    public async Task O_jwks_publica_so_os_campos_da_chave_publica_sem_envelope()
    {
        // Arrange
        var client = Client;

        // Act
        var response = await client.GetAsync(JwksPath, CancellationToken);

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var body = await ReadJsonAsync(response);
        Assert.Equal(["keys"], PropertyNames(body));
        var key = Assert.Single(body.GetProperty("keys").EnumerateArray());
        Assert.Equal(["kty", "crv", "x", "y", "kid", "use", "alg"], PropertyNames(key));
        Assert.Equal(
            ("EC", "P-256", "sig", "ES256"),
            (key.GetProperty("kty").GetString(), key.GetProperty("crv").GetString(),
                key.GetProperty("use").GetString(), key.GetProperty("alg").GetString()));
    }

    [Fact]
    public async Task A_mesma_chave_tem_o_mesmo_kid_depois_de_reiniciar_o_servico()
    {
        // Arrange
        var before = await Client.GetStringAsync(JwksPath, CancellationToken);
        using var restarted = NewFactory().CreateClient();

        // Act
        var after = await restarted.GetStringAsync(JwksPath, CancellationToken);

        // Assert
        Assert.Equal(
            Assert.Single(new JsonWebKeySet(before).Keys).Kid,
            Assert.Single(new JsonWebKeySet(after).Keys).Kid);
        Assert.Equal(before, after);
    }
}
