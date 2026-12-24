namespace Rende.Auth.Domain.Enums;

// O valor 0 é uma recusa: um resultado não preenchido nunca conta como troca feita.
public enum TokenExchange
{
    SessionEnded,
    Reused,
    JustExchanged,
    Exchanged
}
