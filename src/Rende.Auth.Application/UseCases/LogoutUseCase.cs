using Microsoft.Extensions.Logging;
using Rende.Auth.Application.Common;
using Rende.Auth.Application.Sessions;

namespace Rende.Auth.Application.UseCases;

public interface ILogoutUseCase
{
    Task<ApiResponse<object>> ExecuteAsync(string? refreshToken);
}

public sealed class LogoutUseCase(ISessionRepository sessions, TimeProvider timeProvider, ILogger<LogoutUseCase> logger)
    : ILogoutUseCase
{
    // Sucesso também sem cookie, com token desconhecido ou com a sessão já encerrada (RN-11).
    public async Task<ApiResponse<object>> ExecuteAsync(string? refreshToken)
    {
        var owner = await sessions.RevokeByTokenAsync(refreshToken, timeProvider);

        if (owner is not null)
        {
            logger.LogInformation("Saída da conta {UserId}.", owner.UserId);
        }

        return ApiResponse<object>.NoContent();
    }
}
