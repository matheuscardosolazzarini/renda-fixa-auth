namespace Rende.Auth.Application.Accounts;

// Classe, e não record: o ToString gerado de um record imprimiria o CredentialStamp (RN-20).
public sealed class PasswordCheck(bool matches, string? credentialStamp)
{
    public bool Matches { get; } = matches;

    // Lido junto com o hash conferido: diferente na gravação, a credencial mudou no meio do pedido (RN-23).
    public string? CredentialStamp { get; } = credentialStamp;
}
