using Rende.Auth.Domain.Entities;

namespace Rende.Auth.Application.Sessions;

// Sem o CancellationToken do pedido: todas participam de escrita, e parar no meio deixaria quem pediu sem saber se
// gravou.
public interface ISessionRepository
{
    Task AddAsync(Session session);

    // O único caminho para mudar uma sessão: change recebe o estado travado, com o token apresentado, e o que ela fizer
    // é gravado, também quando o resultado é recusa. Ela precisa ser síncrona e rápida: a linha fica travada. Se a conexão
    // cair, ela roda de novo sobre o estado relido: o que ela decide vem só da sessão recebida.
    // null: nenhuma sessão tem esse token. A restrição a classe impede que o null vire o primeiro valor de um enum.
    Task<TResult?> ChangeByTokenAsync<TResult>(byte[] tokenHash, Func<Session, TResult> change) where TResult : class;
}
