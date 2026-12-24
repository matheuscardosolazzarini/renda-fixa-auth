namespace Rende.Auth.Application.Sessions;

// É record, e não o Guid solto, para o null do ChangeByTokenAsync continuar querendo dizer "nenhuma sessão".
internal sealed record SessionOwner(Guid UserId);

internal static class SessionRevocation
{
    // Serve à saída e a quem entra com um cookie antigo. Um token já trocado também encerra a sessão dele (RN-11).
    // null: não há cookie, ou nenhuma sessão tem esse token.
    public static async Task<SessionOwner?> RevokeByTokenAsync(
        this ISessionRepository sessions, string? token, TimeProvider timeProvider)
    {
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        return await sessions.ChangeByTokenAsync(RefreshTokenSecret.HashOf(token), session =>
        {
            session.Revoke(timeProvider.GetUtcNow());

            return new SessionOwner(session.UserId);
        });
    }
}
