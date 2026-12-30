using System.Diagnostics.CodeAnalysis;
using Rende.Auth.Application.Accounts;

namespace Rende.Auth.Application.Passwords;

// Regras da senha nova (RN-02), usadas no cadastro, na troca de senha e no usuário de demonstração. O login não passa
// por aqui.
public sealed class PasswordRules(CommonPasswords commonPasswords)
{
    // Mínimo de 15 quando a senha é o único fator, e máximo de pelo menos 64 (NIST SP 800-63B-4).
    public const int MinLength = 15;
    public const int MaxLength = 128;

    public const string MissingMessage = "Informe a senha.";
    public const string SameAsEmailMessage = "A senha não pode ser igual ao e-mail.";
    public const string CommonMessage = "Esta senha é muito comum. Escolha outra.";
    public static readonly string TooShortMessage = $"A senha precisa ter pelo menos {MinLength} caracteres.";
    public static readonly string TooLongMessage = $"A senha pode ter no máximo {MaxLength} caracteres.";

    // Uma senha só de espaços conta como não informada (RN-02). O login usa a mesma definição.
    public static bool IsMissing([NotNullWhen(false)] string? password) => string.IsNullOrWhiteSpace(password);

    // Devolve o texto do primeiro problema, ou null. O email é null quando o informado está malformado.
    public string? FindProblem(string? password, EmailAddress? email)
    {
        if (IsMissing(password))
        {
            return MissingMessage;
        }

        // Por ponto de código: o Length contaria um emoji como dois.
        var length = password.EnumerateRunes().Count();

        if (length < MinLength)
        {
            return TooShortMessage;
        }

        if (length > MaxLength)
        {
            return TooLongMessage;
        }

        // As duas comparações são com a senha inteira: quem só contém o e-mail ou uma senha comum é aceito.
        if (string.Equals(password, email?.Value, StringComparison.OrdinalIgnoreCase))
        {
            return SameAsEmailMessage;
        }

        return commonPasswords.Contains(password) ? CommonMessage : null;
    }
}
