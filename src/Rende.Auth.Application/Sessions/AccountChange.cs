namespace Rende.Auth.Application.Sessions;

// OtherSessionsEnded: só as que ainda valiam, sem contar a sessão do token apresentado.
public sealed record AccountChange<TResult>(TResult Result, int OtherSessionsEnded);
