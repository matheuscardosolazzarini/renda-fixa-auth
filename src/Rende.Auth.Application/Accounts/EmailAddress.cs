using System.Diagnostics.CodeAnalysis;

namespace Rende.Auth.Application.Accounts;

// E-mail conforme a RN-01. É classe, e não record, para o ToString não levar o endereço ao log (RN-20).
public sealed class EmailAddress
{
    public const int MaxLength = 254;
    public const string MissingMessage = "Informe o e-mail.";
    public const string InvalidMessage = "Confira o e-mail: ele precisa ser parecido com nome@exemplo.com.";

    private EmailAddress(string value) => Value = value;

    // Como foi digitado, sem os espaços das pontas. Comparar sem diferenciar maiúsculas é de quem guarda a conta.
    public string Value { get; }

    // O texto para o e-mail que o TryCreate recusou.
    public static string ProblemWith(string? value) =>
        string.IsNullOrWhiteSpace(value) ? MissingMessage : InvalidMessage;

    public static bool TryCreate(string? value, [NotNullWhen(true)] out EmailAddress? email)
    {
        email = null;

        var trimmed = value?.Trim();

        if (trimmed is null || !IsValid(trimmed))
        {
            return false;
        }

        email = new EmailAddress(trimmed);
        return true;
    }

    private static bool IsValid(string value)
    {
        // Só ASCII visível: letra parecida de outro alfabeto criaria contas que se confundem, e o caractere nulo
        // faria o PostgreSQL recusar a consulta.
        if (value.Length > MaxLength || value.AsSpan().ContainsAnyExceptInRange('!', '~'))
        {
            return false;
        }

        var at = value.IndexOf('@');

        if (at <= 0 || at != value.LastIndexOf('@'))
        {
            return false;
        }

        var domain = value.AsSpan(at + 1);

        return domain.Contains('.') && domain[0] != '.' && domain[^1] != '.';
    }
}
