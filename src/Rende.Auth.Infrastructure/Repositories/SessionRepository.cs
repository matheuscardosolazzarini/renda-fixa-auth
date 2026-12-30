using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Domain.Entities;
using Rende.Auth.Infrastructure.Identity;

namespace Rende.Auth.Infrastructure.Repositories;

// Ordem das travas: primeiro a conta (USERS), depois as sessões; nunca o contrário (D-16). Quem trava uma sessão sem
// ter a conta travada não pede outra linha travada; uma operação que o fizesse abriria caminho para impasse.
public sealed class SessionRepository(AuthDbContext context) : ISessionRepository
{
    public Task<bool> AddAsync(Session session, string? credentialStamp)
    {
        // Antes da primeira tentativa: é por este hash que a repetição reconhece o que já gravou.
        var tokenHash = session.Tokens.Single().TokenHash;

        return InAccountLockAsync<bool>(
            () => Task.FromResult<Guid?>(session.UserId),
            async currentStamp =>
            {
                // A credencial mudou desde que foi conferida (RN-23).
                if (currentStamp != credentialStamp)
                {
                    return (false, null);
                }

                context.Sessions.Add(session);
                await context.SaveChangesAsync();

                return (true, tokenHash);
            });
    }

    // Numa conexão derrubada, o bloco inteiro recomeça do zero, com outra transação. Se o banco tinha confirmado e só a
    // resposta se perdeu, a repetição vê o que ficou gravado: a troca encontra o token já trocado (409, RN-10) e a
    // saída, a sessão já revogada. Nunca saem dois tokens válidos.
    public Task<TResult?> ChangeByTokenAsync<TResult>(byte[] tokenHash, Func<Session, TResult> change)
        where TResult : class =>
        context.Database.CreateExecutionStrategy().ExecuteAsync(() => ChangeInTransactionAsync(tokenHash, change));

    public Task<AccountChange<TResult>?> ChangeWithAccountAsync<TResult>(
        byte[] tokenHash, Func<Session, LockedAccount, TResult> change) where TResult : class
    {
        var sessionId = Guid.Empty;

        return InAccountLockAsync<AccountChange<TResult>?>(
            async () =>
            {
                // Antes das travas: a sessão de um token e a conta dela nunca mudam.
                var owner = await context.RefreshTokens.AsNoTracking()
                    .Where(t => t.TokenHash == tokenHash)
                    .Join(context.Sessions, t => t.SessionId, s => s.Id, (_, s) => new { s.Id, s.UserId })
                    .SingleOrDefaultAsync();

                sessionId = owner?.Id ?? Guid.Empty;

                return owner?.UserId;
            },
            async currentStamp =>
            {
                if (await LockSessionAsync(sessionId, tokenHash) is not { } session)
                {
                    return (null, null);
                }

                var account = new LockedAccount(currentStamp);
                var result = change(session, account);

                // Carregado veio só o apresentado: o outro que ainda não foi trocado é o que change acrescentou.
                var newTokenHash = session.Tokens
                    .SingleOrDefault(t => t.ExchangedAt is null && !t.TokenHash.AsSpan().SequenceEqual(tokenHash))
                    ?.TokenHash;

                // Confirma também quando o resultado é recusa: o erro contado e a revogação por reuso ficam gravados.
                await context.SaveChangesAsync();

                if (account.NewPassword is { } password)
                {
                    await ReplacePasswordAsync(session.UserId, password);
                }

                var ended = account.OtherSessionsEndedAt is { } endedAt
                    ? await EndOtherSessionsAsync(session, endedAt)
                    : 0;

                return (new AccountChange<TResult>(result, ended), newTokenHash);
            });
    }

    // Roda work numa transação, com a linha da conta travada, e confirma. work recebe o SECURITY_STAMP lido na trava e
    // devolve o resultado e, se gravou um token novo, o hash dele. Sem a conta, work não roda e sai o default.
    // Numa conexão derrubada, o bloco recomeça do zero. Se o hash do token novo já está no banco, uma tentativa
    // anterior deste pedido foi confirmada, e sai o resultado dela (D-19).
    private Task<TResult?> InAccountLockAsync<TResult>(
        Func<Task<Guid?>> findAccount, Func<string?, Task<(TResult Result, byte[]? NewTokenHash)>> work)
    {
        // Fica fora do contexto, que cada tentativa limpa.
        (byte[] TokenHash, TResult Result)? attempted = null;

        return context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            context.ChangeTracker.Clear();

            try
            {
                await using var transaction = await context.Database.BeginTransactionAsync();

                if (await findAccount() is not { } userId)
                {
                    return default;
                }

                // ToListAsync pelo mesmo motivo da trava da sessão.
                var stamps = await context.Database
                    .SqlQuery<string?>(
                        $"""SELECT "SECURITY_STAMP" AS "Value" FROM "USERS" WHERE "ID" = {userId} FOR UPDATE""")
                    .ToListAsync();

                // Num comando separado, depois da trava: só agora a transação da tentativa anterior terminou com
                // certeza. E antes de work, que compara o carimbo: o que já foi gravado não volta a ser recusado.
                if (attempted is { } earlier
                    && await context.RefreshTokens.AsNoTracking().AnyAsync(t => t.TokenHash == earlier.TokenHash))
                {
                    return earlier.Result;
                }

                if (stamps is not [var stamp])
                {
                    return default;
                }

                var (result, newTokenHash) = await work(stamp);

                if (newTokenHash is not null)
                {
                    attempted = (newTokenHash, result);
                }

                await transaction.CommitAsync();

                return (TResult?)result;
            }
            catch
            {
                context.ChangeTracker.Clear();
                throw;
            }
        });
    }

    // Trocas e saídas da mesma sessão entram em fila na trava da linha (RN-09). Depende do READ COMMITTED, o padrão do
    // Npgsql: quem esperou lê o que a chamada anterior confirmou.
    private async Task<TResult?> ChangeInTransactionAsync<TResult>(byte[] tokenHash, Func<Session, TResult> change)
        where TResult : class
    {
        // O EF devolveria a entidade que já rastreia, com os valores de antes, no lugar da linha lida depois da trava.
        context.ChangeTracker.Clear();

        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync();

            var sessionId = await context.RefreshTokens.AsNoTracking()
                .Where(t => t.TokenHash == tokenHash)
                .Select(t => (Guid?)t.SessionId)
                .SingleOrDefaultAsync();

            if (sessionId is null)
            {
                return null;
            }

            if (await LockSessionAsync(sessionId.Value, tokenHash) is not { } session)
            {
                return null;
            }

            var result = change(session);

            // Confirma também quando o resultado é recusa: a revogação por reuso precisa ficar gravada (RN-10).
            await context.SaveChangesAsync();
            await transaction.CommitAsync();

            return result;
        }
        catch
        {
            // O que a mudança deixou pela metade não pode ir junto na próxima gravação deste escopo.
            context.ChangeTracker.Clear();
            throw;
        }
    }

    // Dentro da transação de quem chama. null: a sessão foi excluída entre a busca e a trava.
    private async Task<Session?> LockSessionAsync(Guid sessionId, byte[] tokenHash)
    {
        // ToListAsync, e não SingleOrDefaultAsync, para o EF não envolver o FOR UPDATE numa subconsulta.
        var sessions = await context.Sessions
            .FromSql($"""SELECT * FROM "SESSIONS" WHERE "ID" = {sessionId} FOR UPDATE""")
            .ToListAsync();

        if (sessions is not [var session])
        {
            return null;
        }

        // Só depois da trava, para enxergar a troca de quem passou antes. O EF o liga à sessão.
        await context.RefreshTokens
            .Where(t => t.SessionId == session.Id && t.TokenHash == tokenHash)
            .LoadAsync();

        return session;
    }

    // Sem o UserManager.ChangePasswordAsync, que calcularia o hash com as linhas travadas e não conhece as sessões
    // (D-18). Os dois carimbos mudam junto com a senha: é pelo SECURITY_STAMP que um login em andamento percebe a
    // troca. O bloqueio do login não é tocado (RN-22).
    private Task ReplacePasswordAsync(Guid userId, PasswordHash password)
    {
        var securityStamp = RandomNumberGenerator.GetHexString(40);
        var concurrencyStamp = RandomNumberGenerator.GetHexString(40);

        return context.Users
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(u => u.PasswordHash, password.Value)
                .SetProperty(u => u.SecurityStamp, securityStamp)
                .SetProperty(u => u.ConcurrencyStamp, concurrencyStamp));
    }

    // Sem filtro de validade, de propósito (D-16, medido): com ele, uma sessão que vence enquanto outra transação a
    // renova é avaliada pela versão antiga da linha, pulada sem esperar, e continua viva depois da troca de senha.
    // Devolve quantas ainda valiam, para o log, pelo Session.ExpiresAt, sem repetir em SQL os prazos da RN-08.
    private async Task<int> EndOtherSessionsAsync(Session current, DateTimeOffset now)
    {
        var ended = await context.Sessions
            .FromSql(
                $"""
                UPDATE "SESSIONS" SET "REVOKED_AT" = {now}
                WHERE "USER_ID" = {current.UserId} AND "ID" <> {current.Id} AND "REVOKED_AT" IS NULL
                RETURNING *
                """)
            .AsNoTracking()
            .ToListAsync();

        return ended.Count(session => now < session.ExpiresAt);
    }
}
