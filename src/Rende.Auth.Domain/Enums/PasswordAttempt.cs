namespace Rende.Auth.Domain.Enums;

// O valor 0 é uma recusa: um resultado não preenchido nunca conta como senha conferida.
public enum PasswordAttempt
{
    Paused,
    Wrong,
    WrongAndPaused,
    Accepted
}
