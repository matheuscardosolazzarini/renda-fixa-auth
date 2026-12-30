using Rende.Auth.Domain.Entities;

namespace Rende.Auth.Application.Sessions;

// Sem o CancellationToken do pedido: todas participam de escrita, e parar no meio deixaria quem pediu sem saber se
// gravou.
public interface ISessionRepository
{
    // false: a credencial mudou desde que foi conferida, ou a conta não existe mais, e nada foi gravado.
    Task<bool> AddAsync(Session session, string? credentialStamp);

    // O único caminho para mudar uma sessão: change recebe o estado travado, com o token apresentado, e o que ela fizer
    // é gravado, também quando o resultado é recusa. Ela precisa ser síncrona e rápida: a linha fica travada. Se a conexão
    // cair, ela roda de novo sobre o estado relido: o que ela decide vem só da sessão recebida.
    // null: nenhuma sessão tem esse token. A restrição a classe impede que o null vire o primeiro valor de um enum.
    Task<TResult?> ChangeByTokenAsync<TResult>(byte[] tokenHash, Func<Session, TResult> change) where TResult : class;

    // Para o que mexe também na conta ou nas outras sessões dela (RN-23): a conta é travada antes da sessão, e a
    // sessão, a senha e o fim das outras são gravados juntos, também quando o resultado é recusa. change segue as
    // regras do ChangeByTokenAsync, e a LockedAccount que ela recebe é nova a cada tentativa. Se a conexão cair depois
    // de gravado um token novo, a repetição o reconhece e devolve o resultado daquela tentativa, sem rodar change outra
    // vez.
    // null: nenhuma sessão tem esse token.
    Task<AccountChange<TResult>?> ChangeWithAccountAsync<TResult>(
        byte[] tokenHash, Func<Session, LockedAccount, TResult> change) where TResult : class;
}
