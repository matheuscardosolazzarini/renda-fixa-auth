using Microsoft.EntityFrameworkCore;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Domain.Entities;
using Rende.Auth.Infrastructure.Identity;

namespace Rende.Auth.Infrastructure.Repositories;

public sealed class SessionRepository(AuthDbContext context) : ISessionRepository
{
    // Se o banco gravou e a resposta se perdeu, a repetição viola a chave primária: dá 500 e a sessão fica sem dono,
    // porque o token nunca saiu.
    public async Task AddAsync(Session session)
    {
        context.Sessions.Add(session);
        await context.SaveChangesAsync();
    }

    // Numa conexão derrubada, o bloco inteiro recomeça do zero, com outra transação. Se o banco tinha confirmado e só a
    // resposta se perdeu, a repetição vê o que ficou gravado: a troca encontra o token já trocado (409, RN-10) e a
    // saída, a sessão já revogada. Nunca saem dois tokens válidos.
    public Task<TResult?> ChangeByTokenAsync<TResult>(byte[] tokenHash, Func<Session, TResult> change)
        where TResult : class =>
        context.Database.CreateExecutionStrategy().ExecuteAsync(() => ChangeInTransactionAsync(tokenHash, change));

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

            // ToListAsync, e não SingleOrDefaultAsync, para o EF não envolver o FOR UPDATE numa subconsulta.
            var sessions = await context.Sessions
                .FromSql($"""SELECT * FROM "SESSIONS" WHERE "ID" = {sessionId.Value} FOR UPDATE""")
                .ToListAsync();

            // A sessão pode ter sido excluída entre a busca e a trava.
            if (sessions is not [var session])
            {
                return null;
            }

            // Só depois da trava, para enxergar a troca de quem passou antes. O EF o liga à sessão.
            await context.RefreshTokens
                .Where(t => t.SessionId == session.Id && t.TokenHash == tokenHash)
                .LoadAsync();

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
}
