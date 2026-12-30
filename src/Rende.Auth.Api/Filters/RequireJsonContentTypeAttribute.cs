using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Rende.Auth.Api.Filters;

// Só application/json no cadastro, no login e na troca de senha: um site alheio não o envia sem a permissão do CORS,
// que o serviço não dá. Não usar [Consumes]: ele recusa já no roteamento, por fora do limite e dos filtros da rota.
[AttributeUsage(AttributeTargets.Method)]
public sealed class RequireJsonContentTypeAttribute : Attribute, IResourceFilter, IOrderedFilter
{
    // Depois do [RejectOtherSite], que fica na ordem 0: outro site leva 403 com qualquer tipo de corpo (RN-13).
    public int Order => 1;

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
