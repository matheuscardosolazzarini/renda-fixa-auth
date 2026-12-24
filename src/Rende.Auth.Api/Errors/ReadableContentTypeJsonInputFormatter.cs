using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;

namespace Rende.Auth.Api.Errors;

// Com um parâmetro vazio no fim do Content-Type ("charset=", "x="), o ASP.NET Core lança ArgumentOutOfRangeException
// ao procurar o charset, já dentro da leitura do corpo. Recusar o cabeçalho aqui faz o framework responder 415.
public sealed class ReadableContentTypeJsonInputFormatter(
    JsonOptions options, ILogger<SystemTextJsonInputFormatter> logger)
    : SystemTextJsonInputFormatter(options, logger)
{
    public override bool CanRead(InputFormatterContext context) =>
        base.CanRead(context) && IsReadable(context.HttpContext.Request.ContentType!);

    private static bool IsReadable(string contentType)
    {
        try
        {
            // O mesmo interpretador que falharia na leitura. A captura envolve só esta chamada, com o texto do
            // cabeçalho como única entrada: a exceção de qualquer outra origem continua sendo erro do serviço.
            _ = new MediaType(contentType).GetParameter("charset");
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }
}
