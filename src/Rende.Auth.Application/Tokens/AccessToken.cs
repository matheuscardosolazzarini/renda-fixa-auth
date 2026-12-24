namespace Rende.Auth.Application.Tokens;

// É classe, e não record, porque o ToString gerado de um record imprimiria o token.
public sealed class AccessToken(string value, DateTimeOffset expiresAt)
{
    public string Value { get; } = value;

    public DateTimeOffset ExpiresAt { get; } = expiresAt;
}
