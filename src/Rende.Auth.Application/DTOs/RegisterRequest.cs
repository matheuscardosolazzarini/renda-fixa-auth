namespace Rende.Auth.Application.DTOs;

// É classe, e não record, porque o ToString gerado de um record imprimiria a senha.
public sealed class RegisterRequest(string? email, string? password)
{
    public string? Email { get; } = email;

    public string? Password { get; } = password;
}
