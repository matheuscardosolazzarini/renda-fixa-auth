using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.Tokens;
using Rende.Auth.Domain.Entities;

namespace Rende.Auth.Application.Sessions;

// Abre a sessão de quem acabou de entrar, pelo cadastro ou pelo login.
public sealed class SessionOpener(ISessionRepository sessions, IAccessTokenIssuer tokens, TimeProvider timeProvider)
{
    public async Task<AuthResult> OpenAsync(Account account, string? currentToken)
    {
        // A sessão do cookie recebido acaba antes de a nova existir (RN-11). Sem isso, quem copiou o cookie antigo
        // continuaria dentro, porque o navegador da pessoa nunca mais o apresentaria (ASVS 5.0, 7.2.4).
        await sessions.RevokeByTokenAsync(currentToken, timeProvider);

        var refreshToken = RefreshTokenSecret.Generate();
        var session = Session.Start(account.Id, refreshToken.Hash, timeProvider.GetUtcNow());
        await sessions.AddAsync(session);

        return AuthResult.From(account, tokens.Issue(account.Id), refreshToken, session.ExpiresAt);
    }
}
