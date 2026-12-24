namespace Rende.Auth.Domain.Common;

public class DomainException : Exception
{
    public DomainException(string message, string? detail = null, IReadOnlyList<string>? fields = null)
        : base(message)
    {
        Detail = detail;
        Fields = fields ?? [];
    }

    // Só para o log: nunca vai na resposta e nunca leva texto digitado pela pessoa.
    public string? Detail { get; }

    // Campos do pedido que causaram o erro, com o nome que têm no JSON.
    public IReadOnlyList<string> Fields { get; }

    // Assim os logs que já registram a exceção mostram o detalhe sem mudar o texto deles.
    public override string ToString() =>
        Detail is null ? base.ToString() : $"{base.ToString()}{Environment.NewLine}Detalhe: {Detail}";
}
