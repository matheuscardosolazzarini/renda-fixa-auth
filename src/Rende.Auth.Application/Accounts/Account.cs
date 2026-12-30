namespace Rende.Auth.Application.Accounts;

// CredentialStamp: muda a cada mudança de credencial. Quem abre uma sessão confere que ele ainda é o da conta (RN-23).
public sealed record Account(Guid Id, string Email, bool HasPassword, string? CredentialStamp)
{
    // O ToString gerado de um record imprimiria o e-mail e o CredentialStamp (RN-20).
    public override string ToString() => $"Account {{ Id = {Id} }}";
}
