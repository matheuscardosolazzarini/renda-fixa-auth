using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Rende.Auth.Application.Common;

namespace Rende.Auth.Api.Errors;

// Ponto único em que o detalhe técnico de uma resposta vai para o log. O que sai fora do MVC (middleware) já é coberto
// pelo ToString() da DomainException.
public sealed class ErrorDetailLoggingFilter(ILogger<ErrorDetailLoggingFilter> logger) : IAlwaysRunResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is ObjectResult { Value: ApiResponse { LogDetail: { } detail } } result)
        {
            logger.LogInformation("Resposta {StatusCode}: {Detail}", result.StatusCode, detail);
        }
    }

    public void OnResultExecuted(ResultExecutedContext context)
    {
    }
}
