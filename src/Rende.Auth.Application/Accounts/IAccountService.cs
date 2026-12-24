namespace Rende.Auth.Application.Accounts;

// Sem o CancellationToken do pedido: todas participam de escrita, e parar no meio deixaria quem pediu sem saber se
// gravou.
public interface IAccountService
{
    // null: o e-mail já tem conta.
    Task<Account?> CreateAsync(EmailAddress email, string password);

    // null: qualquer recusa da RN-04. O motivo vai para o log de quem implementa.
    Task<Account?> AuthenticateAsync(EmailAddress email, string password);

    Task<Account?> FindAsync(Guid id);
}
