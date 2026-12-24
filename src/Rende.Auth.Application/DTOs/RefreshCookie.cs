namespace Rende.Auth.Application.DTOs;

// O que só pode ir no cookie (RN-12). É classe, e não record, porque o ToString gerado imprimiria o token.
public sealed class RefreshCookie(string token, DateTimeOffset expiresAt)
{
    public string Token { get; } = token;

    // O vencimento da sessão, de onde sai o Max-Age.
    public DateTimeOffset ExpiresAt { get; } = expiresAt;
}
