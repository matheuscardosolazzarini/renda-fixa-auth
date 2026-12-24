namespace Rende.Auth.Application.DTOs;

// É classe, e não record, para o ToString não levar o e-mail ao log (RN-20).
public sealed class UserResponse(Guid id, string email)
{
    public Guid Id { get; } = id;

    public string Email { get; } = email;
}
