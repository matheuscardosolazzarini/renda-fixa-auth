namespace Rende.Auth.Application.DTOs;

// O corpo de sucesso de cadastro, login, renovação e troca de senha: a única parte que vira JSON. O token de renovação
// não tem campo aqui (RN-12). É classe, e não record, porque o ToString gerado imprimiria o token de acesso.
public sealed class AuthResponse(string accessToken, DateTimeOffset expiresAt, UserResponse user)
{
    public string AccessToken { get; } = accessToken;

    // O vencimento do token de acesso, e não o da sessão.
    public DateTimeOffset ExpiresAt { get; } = expiresAt;

    public UserResponse User { get; } = user;
}
