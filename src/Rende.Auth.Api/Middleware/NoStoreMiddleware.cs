namespace Rende.Auth.Api.Middleware;

// Nenhuma resposta de /api/auth pode ficar em cache (RN-15), inclusive a de erro e a de rota que não existe.
public sealed class NoStoreMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        // O StartsWithSegments não diferencia maiúsculas, como o roteamento.
        if (context.Request.Path.StartsWithSegments("/api/auth"))
        {
            // Só na hora de enviar: o tratador de exceção limpa os cabeçalhos antes de escrever o 500.
            context.Response.OnStarting(
                static state =>
                {
                    ((HttpResponse)state).Headers.CacheControl = "no-store";
                    return Task.CompletedTask;
                },
                context.Response);
        }

        return next(context);
    }
}
