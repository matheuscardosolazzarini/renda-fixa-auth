using System.Text.Json.Serialization;

namespace Rende.Auth.Application.Tokens;

// Os campos publicados no JWKS, e nenhum outro (RN-07). Os nomes são os da RFC 7517.
public sealed record PublicJwk(
    [property: JsonPropertyName("kty")] string Kty,
    [property: JsonPropertyName("crv")] string Crv,
    [property: JsonPropertyName("x")] string X,
    [property: JsonPropertyName("y")] string Y,
    [property: JsonPropertyName("kid")] string Kid,
    [property: JsonPropertyName("use")] string Use,
    [property: JsonPropertyName("alg")] string Alg);
