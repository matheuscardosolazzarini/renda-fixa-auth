namespace Rende.Auth.Application.DTOs;

// É classe, e não record, porque o ToString gerado de um record imprimiria as senhas.
public sealed class ChangePasswordRequest(string? currentPassword, string? newPassword)
{
    public string? CurrentPassword { get; } = currentPassword;

    public string? NewPassword { get; } = newPassword;
}
