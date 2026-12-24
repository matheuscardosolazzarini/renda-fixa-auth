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

    public TokenExchange Exchange(byte[] presentedHash, byte[] newHash, DateTimeOffset now)
    {
        // Sessão sem o token apresentado é erro de quem a carregou, e não uma resposta possível.
        var presented = _tokens.SingleOrDefault(token => token.TokenHash.AsSpan().SequenceEqual(presentedHash))
            ?? throw new InvalidOperationException("A sessão não tem o token apresentado carregado.");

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

        // O novo nasce antes de marcar o antigo: se o hash dele for recusado, a sessão não muda.
        var next = new RefreshToken(Id, newHash);

        presented.MarkExchanged(now);
        _tokens.Add(next);
        LastUsedAt = now;

        return TokenExchange.Exchanged;
    }

    public void Revoke(DateTimeOffset now) => RevokedAt ??= now;
}
