namespace Rende.Auth.Application.Accounts;

// Classe, e não record: o ToString gerado de um record imprimiria o hash (RN-20).
public sealed class PasswordHash(string value)
{
    public string Value { get; } = value;
}
