using Microsoft.Extensions.Logging;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Common;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Application.Tokens;
using Rende.Auth.Domain.Enums;

namespace Rende.Auth.Application.UseCases;

public interface IRefreshUseCase
{
    Task<ApiResponse<AuthResult>> ExecuteAsync(string? refreshToken);
}

public sealed class RefreshUseCase(
    ISessionRepository sessions,
    IAccountService accounts,
    IAccessTokenIssuer tokens,
    TimeProvider timeProvider,
    ILogger<RefreshUseCase> logger) : IRefreshUseCase
{
    public const string EndedMessage = "Sua sessão terminou. Entre de novo.";
    public const string JustExchangedMessage = "Sua sessão acabou de ser renovada em outra aba. Tente de novo.";

    public async Task<ApiResponse<AuthResult>> ExecuteAsync(string? refreshToken)
    {
        if (string.IsNullOrEmpty(refreshToken))
        {
            return Ended();
        }

        var presented = RefreshTokenSecret.HashOf(refreshToken);
        // Gerado antes: a mudança roda com a linha travada.
        var next = RefreshTokenSecret.Generate();

        var change = await sessions.ChangeByTokenAsync(presented, session =>
        {
            // A hora é lida depois da trava: quem esperou usa a hora em que de fato troca.
            var exchange = session.Exchange(presented, next.Hash, timeProvider.GetUtcNow());

            return new SessionExchange(exchange, session.UserId, session.ExpiresAt);
        });

        if (change is null)
        {
            return Ended();
        }

        if (change.Exchange == TokenExchange.JustExchanged)
        {
            return ApiResponse<AuthResult>.Conflict(JustExchangedMessage);
        }

        if (change.Exchange == TokenExchange.Reused)
        {
            logger.LogWarning(
                "Token de renovação reapresentado depois da troca: a sessão da conta {UserId} foi revogada.",
                change.UserId);
        }

        // Só a troca feita segue: qualquer outro resultado é sessão encerrada.
        if (change.Exchange != TokenExchange.Exchanged)
        {
            return Ended();
        }

        var account = await accounts.FindAsync(change.UserId);

        return account is null
            ? Ended()
            : ApiResponse<AuthResult>.Ok(AuthResult.From(account, tokens.Issue(account.Id), next, change.ExpiresAt));
    }

    private static ApiResponse<AuthResult> Ended() => ApiResponse<AuthResult>.Error(401, EndedMessage);

    private sealed record SessionExchange(TokenExchange Exchange, Guid UserId, DateTimeOffset ExpiresAt);
}
