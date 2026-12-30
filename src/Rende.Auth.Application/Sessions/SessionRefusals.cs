using Microsoft.Extensions.Logging;
using Rende.Auth.Application.Common;
using Rende.Auth.Domain.Enums;

namespace Rende.Auth.Application.Sessions;

// As respostas a quem apresenta um token que não vale: as mesmas na renovação, na troca de senha e na saída de todos
// (RN-21 e RN-24).
internal static class SessionRefusals
{
    private const string EndedMessage = "Sua sessão terminou. Entre de novo.";
    private const string JustExchangedMessage = "Sua sessão acabou de ser renovada em outra aba. Tente de novo.";

    public static ApiResponse<T> Ended<T>() => ApiResponse<T>.Error(401, EndedMessage);

    // Chamado depois da gravação, fora do bloco que se repete: o reuso vai ao log uma vez.
    public static ApiResponse<T> For<T>(TokenExchange refusal, Guid userId, ILogger logger)
    {
        if (refusal == TokenExchange.JustExchanged)
        {
            return ApiResponse<T>.Conflict(JustExchangedMessage);
        }

        if (refusal == TokenExchange.Reused)
        {
            logger.LogWarning(
                "Token de renovação reapresentado depois da troca: a sessão da conta {UserId} foi revogada.", userId);
        }

        return Ended<T>();
    }
}
