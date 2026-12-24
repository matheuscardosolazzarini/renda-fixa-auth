using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Rende.Auth.Api.Filters;

// Só application/json no cadastro e no login: um site alheio não o envia sem a permissão do CORS, que o serviço não dá.
// O [Consumes] sozinho não basta, porque aceita qualquer tipo terminado em +json.
[AttributeUsage(AttributeTargets.Method)]
public sealed class RequireJsonContentTypeAttribute : Attribute, IResourceFilter
{
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        var contentType = context.HttpContext.Request.GetTypedHeaders().ContentType;

        if (contentType is null || !contentType.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase))
        {
            context.Result = new UnsupportedMediaTypeResult();
        }
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
