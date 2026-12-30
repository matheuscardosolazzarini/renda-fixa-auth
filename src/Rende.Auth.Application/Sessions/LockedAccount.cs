using Rende.Auth.Application.Accounts;

namespace Rende.Auth.Application.Sessions;

// A conta de uma sessão, travada. Só guarda o que foi pedido: quem grava é o repositório, na mesma transação.
public sealed class LockedAccount(string? credentialStamp)
{
    public string? CredentialStamp { get; } = credentialStamp;

    public DateTimeOffset? OtherSessionsEndedAt { get; private set; }

    public PasswordHash? NewPassword { get; private set; }

    public void EndOtherSessions(DateTimeOffset now) => OtherSessionsEndedAt = now;

    // Senha nova nunca deixa as outras sessões de pé (RN-21).
    public void ReplacePassword(PasswordHash hash, DateTimeOffset now)
    {
        NewPassword = hash;
        EndOtherSessions(now);
    }
}
