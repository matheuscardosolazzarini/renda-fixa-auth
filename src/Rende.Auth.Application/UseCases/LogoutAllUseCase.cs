using Microsoft.Extensions.Logging;
using Rende.Auth.Application.Common;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Domain.Enums;

namespace Rende.Auth.Application.UseCases;

public interface ILogoutAllUseCase
{
    Task<ApiResponse<object>> ExecuteAsync(string? refreshToken);
}

public sealed class LogoutAllUseCase(
    ISessionRepository sessions, TimeProvider timeProvider, ILogger<LogoutAllUseCase> logger) : ILogoutAllUseCase
{
    // Ao contrário da saída (RN-11), exige sessão válida: um token antigo não derruba as demais. Não pede a senha
    // (D-21).
    public async Task<ApiResponse<object>> ExecuteAsync(string? refreshToken)
    {
        if (string.IsNullOrEmpty(refreshToken))
        {
            return SessionRefusals.Ended<object>();
        }

        var presented = RefreshTokenSecret.HashOf(refreshToken);

        var change = await sessions.ChangeWithAccountAsync(presented, (session, account) =>
        {
            var now = timeProvider.GetUtcNow();
            var refusal = session.FindRefusal(presented, now);

            if (refusal is null)
            {
                session.Revoke(now);
                account.EndOtherSessions(now);
            }

            return new Outcome(session.UserId, refusal);
        });

        if (change is null)
        {
            return SessionRefusals.Ended<object>();
        }

        if (change.Result.Refusal is { } refused)
        {
            return SessionRefusals.For<object>(refused, change.Result.UserId, logger);
        }

        // Mais a deste aparelho, que não está entre as outras (D-23).
        logger.LogInformation(
            "Saída de todos os aparelhos da conta {UserId}. Sessões encerradas: {Sessions}.",
            change.Result.UserId, change.OtherSessionsEnded + 1);

        return ApiResponse<object>.NoContent();
    }

    private sealed record Outcome(Guid UserId, TokenExchange? Refusal);
}
