namespace Rende.Auth.Api.Startup;

// A URL pode trazer senha (RN-20). Nestas categorias do framework, que a escrevem, nada abaixo de Warning sai,
// qualquer que seja a configuração.
internal static class UrlLogFloor
{
    // Começos de nome: o pedido, o que o Kestrel recusa antes dele e os caminhos recusados em HTTP/2 e HTTP/3.
    private static readonly string[] Categories =
    [
        "Microsoft.AspNetCore.Hosting.Diagnostics",
        "Microsoft.AspNetCore.Server.Kestrel.BadRequests",
        "Microsoft.AspNetCore.Server.Kestrel.Http2",
        "Microsoft.AspNetCore.Server.Kestrel.Http3",
    ];

    // Uma regra a mais perderia para uma mais específica do ambiente, como a do provedor ou a com curinga. O corte vai
    // dentro de todas: vale qualquer que seja a escolhida.
    public static IServiceCollection AddUrlLogFloor(this IServiceCollection services) =>
        services.PostConfigure<LoggerFilterOptions>(options =>
        {
            // Para quando nenhuma regra se aplica. Na frente da lista, perde para qualquer outra.
            options.Rules.Insert(0, new LoggerFilterRule(null, null, options.MinLevel, null));

            for (var index = 0; index < options.Rules.Count; index++)
            {
                var rule = options.Rules[index];
                options.Rules[index] = new LoggerFilterRule(
                    rule.ProviderName,
                    rule.CategoryName,
                    rule.LogLevel,
                    (provider, category, level) => (level >= LogLevel.Warning || !WritesUrl(category))
                        && (rule.Filter?.Invoke(provider, category, level) ?? true));
            }
        });

    private static bool WritesUrl(string? category) =>
        category is not null
        && Categories.Any(prefix => category.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
}
