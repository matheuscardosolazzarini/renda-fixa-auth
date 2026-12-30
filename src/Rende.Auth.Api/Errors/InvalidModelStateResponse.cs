using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Rende.Auth.Application.Common;

namespace Rende.Auth.Api.Errors;

public static class InvalidModelStateResponse
{
    // Só os campos desta lista entram em fields: uma chave que não está aqui não tem como ser apontada a uma pessoa.
    // A ordem é a das frases na resposta.
    private static readonly (string Field, string Label)[] Labels =
    [
        ("email", "o e-mail"),
        ("password", "a senha"),
        ("currentPassword", "a senha atual"),
        ("newPassword", "a senha nova"),
    ];

    public static IActionResult Create(ActionContext context)
    {
        // Chaves "$.campo" vêm de falha de leitura dentro do corpo JSON. O corpo como um todo ("", "request", "$") e
        // as chaves desconhecidas não estão nos rótulos e ficam sem campo.
        var invalid = context.ModelState
            .Where(pair => pair.Value is { Errors.Count: > 0 })
            .Select(pair => JsonNamingPolicy.CamelCase.ConvertName(
                pair.Key.StartsWith("$.", StringComparison.Ordinal) ? pair.Key[2..] : pair.Key))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var known = Labels.Where(label => invalid.Contains(label.Field)).ToArray();
        string[] fields = [.. known.Select(label => label.Field)];

        // A mensagem original do ASP.NET Core nunca é reaproveitada, nem na resposta nem no log: ela repete pedaços do
        // corpo, que tem a senha (RN-20), além de trazer nomes de tipos do .NET.
        var message = known.Length > 0
            ? string.Join(" ", known.Select(label => $"Confira {label.Label}: o valor enviado não é válido."))
            : StatusCodeMessage.UnreadableRequest;

        var logDetail = fields.Length > 0
            ? $"Dados ilegíveis no pedido, nos campos: {string.Join(", ", fields)}."
            : "Dados ilegíveis no pedido.";

        var response = ApiResponse<object>.BadRequest(message, logDetail, fields);

        return new ObjectResult(response) { StatusCode = response.StatusCode };
    }
}
