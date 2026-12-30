using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.Tokens;
using Rende.Auth.Domain.Entities;

namespace Rende.Auth.Application.Sessions;

// Abre a sessão de quem acabou de entrar, pelo cadastro ou pelo login.
public sealed class SessionOpener(ISessionRepository sessions, IAccessTokenIssuer tokens, TimeProvider timeProvider)
{
    // null: a credencial da conta mudou desde que foi conferida (RN-23). Nada foi aberto nem encerrado.
    public async Task<AuthResult?> OpenAsync(Account account, string? currentToken)
    {
        var refreshToken = RefreshTokenSecret.Generate();
        var session = Session.Start(account.Id, refreshToken.Hash, timeProvider.GetUtcNow());

        if (!await sessions.AddAsync(session, account.CredentialStamp))
        {
            return null;
        }

        // A sessão do cookie recebido acaba na abertura da nova (RN-11). Sem isso, quem copiou o cookie antigo
        // continuaria dentro, porque o navegador da pessoa nunca mais o apresentaria (ASVS 5.0, 7.2.4). Só depois de a
        // nova ser gravada: um login recusado não encerra nada.
        await sessions.RevokeByTokenAsync(currentToken, timeProvider);

        return AuthResult.From(account, tokens.Issue(account.Id), refreshToken, session.ExpiresAt);
    }
}
