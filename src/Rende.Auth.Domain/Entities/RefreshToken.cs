using System.Security.Cryptography;
using Rende.Auth.Domain.Common;

namespace Rende.Auth.Domain.Entities;

public sealed class RefreshToken : BaseEntity
{
    public Guid SessionId { get; private set; }

    // SHA-256 do token. O valor em claro não entra no domínio.
    public byte[] TokenHash { get; private set; } = [];

    public DateTimeOffset? ExchangedAt { get; private set; }

    internal RefreshToken(Guid sessionId, byte[] tokenHash)
    {
        if (tokenHash is not { Length: SHA256.HashSizeInBytes })
        {
            throw new DomainException(
                "Não foi possível abrir a sessão. Tente de novo.",
                $"O hash do token de renovação precisa ter {SHA256.HashSizeInBytes} bytes.");
        }

        SessionId = sessionId;
        TokenHash = tokenHash;
    }

    // Construtor privado sem parâmetros, para materialização pelo EF Core.
    private RefreshToken()
    {
    }

    internal void MarkExchanged(DateTimeOffset now) => ExchangedAt = now;
}
