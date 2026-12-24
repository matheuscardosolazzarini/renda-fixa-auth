using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Rende.Auth.Application.Common;

namespace Rende.Auth.Api.Filters;

// RN-13 (OWASP CSRF, Fetch Metadata). Filtro de recurso: roda antes da ação, e a recusa não toca na sessão nem no
// cookie.
[AttributeUsage(AttributeTargets.Method)]
public sealed class RejectOtherSiteAttribute : Attribute, IResourceFilter
{
    private const string Message = "Este pedido só pode ser feito pelo próprio Rende.";

    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        // O navegador manda um valor só, em minúsculas. Repetido ou com outra grafia, basta um de outro site para
        // recusar.
        var fromOtherSite = context.HttpContext.Request.Headers["Sec-Fetch-Site"]
            .SelectMany(line => (line ?? string.Empty).Split(',', StringSplitOptions.TrimEntries))
            .Any(value => value.Equals("cross-site", StringComparison.OrdinalIgnoreCase)
                || value.Equals("same-site", StringComparison.OrdinalIgnoreCase));

        if (fromOtherSite)
        {
            context.Result = new ObjectResult(ApiResponse<object>.Error(StatusCodes.Status403Forbidden, Message))
            {
                StatusCode = StatusCodes.Status403Forbidden,
            };
        }
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
