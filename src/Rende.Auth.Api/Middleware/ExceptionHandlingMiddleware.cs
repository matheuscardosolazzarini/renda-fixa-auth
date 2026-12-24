using System.Text;
using Rende.Auth.Api.Errors;
using Rende.Auth.Application.Common;
using Rende.Auth.Domain.Common;

namespace Rende.Auth.Api.Middleware;

// Rede de segurança para exceção de domínio ou não tratada que escape de um caso de uso, e para o corpo que o servidor
// não consegue ler.
public sealed class ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
{
    private const string InternalErrorMessage = "Ocorreu um erro interno. Tente novamente mais tarde.";

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (DomainException ex)
        {
            logger.LogWarning(ex, "Violação de regra de negócio capturada pelo middleware.");
            await WriteResponseAsync(context, ApiResponse<object>.BadRequest(ex));
        }
        // Corpo que não dá para ler é erro de quem chama, e não do serviço: por isso Information. A exceção do Kestrel
        // herda desta e traz o status.
        catch (BadHttpRequestException ex)
        {
            var statusCode = ex.StatusCode is StatusCodes.Status413PayloadTooLarge or StatusCodes.Status408RequestTimeout
                ? ex.StatusCode
                : StatusCodes.Status400BadRequest;
            await WriteRejectedBodyAsync(context, ex, statusCode);
        }
        // Bytes que não batem com o charset declarado no Content-Type.
        catch (DecoderFallbackException ex)
        {
            await WriteRejectedBodyAsync(context, ex, StatusCodes.Status400BadRequest);
        }
        // O Kestrel entrega assim, e não como BadHttpRequestException, o tamanho de pedaço chunked que não cabe num
        // int. Qualquer outra IOException com o cliente ainda lá é falha do serviço.
        catch (IOException ex) when (ex.InnerException is OverflowException)
        {
            await WriteRejectedBodyAsync(context, ex, StatusCodes.Status400BadRequest);
        }
        // Cliente que desistiu não é falha do serviço. Sem resposta a quem responder: o 499 só aparece no log. A
        // conexão derrubada no meio do corpo chega como IOException.
        catch (Exception ex) when (ex is OperationCanceledException or IOException
            && context.RequestAborted.IsCancellationRequested)
        {
            logger.LogInformation(ex, "Pedido abandonado pelo cliente.");
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Exceção não tratada capturada pelo middleware.");
            await WriteResponseAsync(context, ApiResponse<object>.InternalError(InternalErrorMessage));
        }
    }

    private Task WriteRejectedBodyAsync(HttpContext context, Exception exception, int statusCode)
    {
        // Só o tipo: a mensagem da exceção pode repetir bytes do corpo, que tem a senha (RN-20).
        logger.LogInformation(
            "Corpo do pedido recusado com {StatusCode} ({ExceptionType}).", statusCode, exception.GetType().Name);

        return WriteResponseAsync(
            context, ApiResponse<object>.Error(statusCode, StatusCodeMessage.ForRejectedBody(statusCode)));
    }

    private static Task WriteResponseAsync(HttpContext context, ApiResponse<object> response)
    {
        if (context.Response.HasStarted)
        {
            return Task.CompletedTask;
        }

        context.Response.StatusCode = response.StatusCode;
        return context.Response.WriteAsJsonAsync(response);
    }
}
