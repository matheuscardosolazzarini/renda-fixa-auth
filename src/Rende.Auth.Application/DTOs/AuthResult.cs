using System.Text.Json.Serialization;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Application.Tokens;

namespace Rende.Auth.Application.DTOs;

// A parte pública e a do cookie. Quem responde usa só a pública: ApiResponse<AuthResult>.Map(result => result.Body).
public sealed class AuthResult(AuthResponse body, RefreshCookie cookie)
{
    public AuthResponse Body { get; } = body;

    // Segunda trava: nem serializado inteiro o token vai para um corpo.
    [JsonIgnore]
    public RefreshCookie Cookie { get; } = cookie;

    public static AuthResult From(
        Account account, AccessToken accessToken, RefreshTokenSecret refreshToken, DateTimeOffset sessionExpiresAt) =>
        new(
            new AuthResponse(accessToken.Value, accessToken.ExpiresAt, new UserResponse(account.Id, account.Email)),
            new RefreshCookie(refreshToken.Value, sessionExpiresAt));
}
