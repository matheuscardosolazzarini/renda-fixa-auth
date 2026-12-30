using Rende.Auth.Domain.Common;
using Rende.Auth.Domain.Enums;
using Rende.Auth.Domain.ValueObjects;

namespace Rende.Auth.Domain.Entities;

public sealed class Session : BaseEntity
{
    private readonly List<RefreshToken> _tokens = [];

    public Guid UserId { get; private set; }
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset LastUsedAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }

    // Erros seguidos da senha atual nesta sessão, e não na conta (RN-22).
    public int PasswordFailures { get; private set; }
    public DateTimeOffset? PasswordPausedUntil { get; private set; }

    // O que vier primeiro: o prazo sem uso ou o teto desde o login (RN-08).
    public DateTimeOffset ExpiresAt
    {
        get
        {
            var idle = LastUsedAt + SessionRules.IdleLifetime;
            var absolute = StartedAt + SessionRules.AbsoluteLifetime;

            return idle < absolute ? idle : absolute;
        }
    }

    // Numa sessão vinda do banco, só está aqui o token que foi apresentado.
    public IReadOnlyCollection<RefreshToken> Tokens => _tokens.AsReadOnly();

    private Session(Guid userId, byte[] tokenHash, DateTimeOffset now)
    {
        if (userId == Guid.Empty)
        {
            throw new DomainException("Não foi possível abrir a sessão. Tente de novo.", "A sessão precisa de uma conta.");
        }

        UserId = userId;
        StartedAt = now;
        LastUsedAt = now;
        _tokens.Add(new RefreshToken(Id, tokenHash));
    }

    // Construtor privado sem parâmetros, para materialização pelo EF Core.
    private Session()
    {
    }

    public static Session Start(Guid userId, byte[] tokenHash, DateTimeOffset now) => new(userId, tokenHash, now);

    // null: o token apresentado vale. O reuso revoga a sessão já nesta conferência (RN-10).
    public TokenExchange? FindRefusal(byte[] presentedHash, DateTimeOffset now)
    {
        var presented = PresentedToken(presentedHash);

        // No instante exato do vencimento a sessão já não vale.
        if (RevokedAt is not null || now >= ExpiresAt)
        {
            return TokenExchange.SessionEnded;
        }

        if (presented.ExchangedAt is { } exchangedAt)
        {
            // Uma diferença negativa, por ajuste do relógio, também conta como "há pouco".
            if (now - exchangedAt <= SessionRules.ReuseGracePeriod)
            {
                return TokenExchange.JustExchanged;
            }

            // RN-10: alguém pode ter copiado o token.
            Revoke(now);

            return TokenExchange.Reused;
        }

        return null;
    }

    public TokenExchange Exchange(byte[] presentedHash, byte[] newHash, DateTimeOffset now)
    {
        if (FindRefusal(presentedHash, now) is { } refusal)
        {
            return refusal;
        }

        var presented = PresentedToken(presentedHash);

        // O novo nasce antes de marcar o antigo: se o hash dele for recusado, a sessão não muda.
        var next = new RefreshToken(Id, newHash);

        presented.MarkExchanged(now);
        _tokens.Add(next);
        LastUsedAt = now;

        return TokenExchange.Exchanged;
    }

    // No instante exato do fim da pausa, a troca já voltou.
    public bool IsPasswordChangePaused(DateTimeOffset now) => now < PasswordPausedUntil;

    public PasswordAttempt AttemptPassword(bool matches, DateTimeOffset now)
    {
        // Durante a pausa nada conta nem estende o prazo, nem com a senha certa.
        if (IsPasswordChangePaused(now))
        {
            return PasswordAttempt.Paused;
        }

        if (matches)
        {
            PasswordFailures = 0;

            return PasswordAttempt.Accepted;
        }

        PasswordFailures++;

        if (PasswordFailures < SessionRules.MaxPasswordFailures)
        {
            return PasswordAttempt.Wrong;
        }

        // A contagem já recomeça aqui: quando a pausa acabar, são mais cinco.
        PasswordFailures = 0;
        PasswordPausedUntil = now + SessionRules.PasswordPause;

        return PasswordAttempt.WrongAndPaused;
    }

    public void Revoke(DateTimeOffset now) => RevokedAt ??= now;

    // Sessão sem o token apresentado é erro de quem a carregou, e não uma resposta possível.
    private RefreshToken PresentedToken(byte[] presentedHash) =>
        _tokens.SingleOrDefault(token => token.TokenHash.AsSpan().SequenceEqual(presentedHash))
        ?? throw new InvalidOperationException("A sessão não tem o token apresentado carregado.");
}
