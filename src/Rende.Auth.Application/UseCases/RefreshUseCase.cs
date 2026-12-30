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
    public async Task<ApiResponse<AuthResult>> ExecuteAsync(string? refreshToken)
    {
        if (string.IsNullOrEmpty(refreshToken))
        {
            return SessionRefusals.Ended<AuthResult>();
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
            return SessionRefusals.Ended<AuthResult>();
        }

        // Só a troca feita segue.
        if (change.Exchange != TokenExchange.Exchanged)
        {
            return SessionRefusals.For<AuthResult>(change.Exchange, change.UserId, logger);
        }

        var account = await accounts.FindAsync(change.UserId);

        return account is null
            ? SessionRefusals.Ended<AuthResult>()
            : ApiResponse<AuthResult>.Ok(AuthResult.From(account, tokens.Issue(account.Id), next, change.ExpiresAt));
    }

    private sealed record SessionExchange(TokenExchange Exchange, Guid UserId, DateTimeOffset ExpiresAt);
}
