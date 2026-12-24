using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Rende.Auth.Application.Tokens;

namespace Rende.Auth.Infrastructure.Security;

public sealed class AccessTokenIssuer(SigningKey signingKey, AccessTokenOptions options, TimeProvider timeProvider)
    : IAccessTokenIssuer
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    // Sem os horários padrão, que acrescentariam o nbf: a RN-06 lista as claims.
    private readonly JsonWebTokenHandler _handler = new() { SetDefaultTimesOnTokenCreation = false };

    // O .NET não documenta o ECDsa como seguro para uso simultâneo, e a chave é uma só. Assinar leva menos de um
    // milissegundo.
    private readonly Lock _signing = new();

    public AccessToken Issue(Guid userId)
    {
        // Segundos inteiros, como no token: o expiresAt da resposta é igual ao exp.
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(timeProvider.GetUtcNow().ToUnixTimeSeconds());
        var expiresAt = issuedAt + Lifetime;

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = options.Issuer,
            Audience = options.Audience,
            // Tipo explícito (RFC 8725, 3.11): outro token assinado com a mesma chave não passa por token de acesso.
            TokenType = "at+jwt",
            IssuedAt = issuedAt.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = userId.ToString(),
                // Identifica o token; não é segredo.
                [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString(),
            },
            SigningCredentials = new SigningCredentials(signingKey.SecurityKey, SecurityAlgorithms.EcdsaSha256),
        };

        lock (_signing)
        {
            return new AccessToken(_handler.CreateToken(descriptor), expiresAt);
        }
    }
}
