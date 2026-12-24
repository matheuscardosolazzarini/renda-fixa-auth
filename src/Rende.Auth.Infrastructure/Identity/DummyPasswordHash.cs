using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Rende.Auth.Infrastructure.Identity;

// Hash de uma senha aleatória e descartada. O login de uma conta que não existe, ou não tem senha, confere contra
// ele e custa o mesmo que o das outras (RN-04).
public sealed class DummyPasswordHash
{
    public DummyPasswordHash(IServiceScopeFactory scopeFactory)
    {
        // O hasher é registrado por escopo; é o mesmo das contas, com as mesmas iterações.
        using var scope = scopeFactory.CreateScope();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<AuthUser>>();

        Value = hasher.HashPassword(new AuthUser(), Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
    }

    public string Value { get; }
}
