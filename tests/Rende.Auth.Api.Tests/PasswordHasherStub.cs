using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Rende.Auth.Infrastructure.Identity;

namespace Rende.Auth.Api.Tests;

// Estado comum às instâncias do decorador, que é criado a cada escopo.
internal sealed class HasherCalls
{
    private int _hashed;
    private int _verified;

    public int Hashed => _hashed;

    public int Verified => _verified;

    public Action? DuringVerification { get; set; }

    public void CountHash() => Interlocked.Increment(ref _hashed);

    public void CountVerification() => Interlocked.Increment(ref _verified);
}

// Exceção à regra de não dublar o Identity, autorizada na spec: conta as chamadas e delega ao hasher real.
internal sealed class PasswordHasherStub(IPasswordHasher<AuthUser> real, HasherCalls calls)
    : IPasswordHasher<AuthUser>
{
    public static void Register(IServiceCollection services, HasherCalls calls) =>
        services.AddScoped<IPasswordHasher<AuthUser>>(provider => new PasswordHasherStub(
            new PasswordHasher<AuthUser>(provider.GetRequiredService<IOptions<PasswordHasherOptions>>()), calls));

    public string HashPassword(AuthUser user, string password)
    {
        calls.CountHash();
        return real.HashPassword(user, password);
    }

    public PasswordVerificationResult VerifyHashedPassword(
        AuthUser user, string hashedPassword, string providedPassword)
    {
        calls.CountVerification();
        var result = real.VerifyHashedPassword(user, hashedPassword, providedPassword);
        calls.DuringVerification?.Invoke();
        return result;
    }
}
