using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Rende.Auth.Domain.Entities;
using Rende.Auth.Domain.Enums;
using Rende.Auth.Infrastructure.Identity;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Infrastructure.Tests.Identity;

[Collection("PostgreSQL")]
public sealed class AuthDbContextTests(PostgreSqlFixture fixture) : DatabaseTestBase(fixture)
{
    // Segundos inteiros: o PostgreSQL guarda até o microssegundo.
    private static readonly DateTimeOffset Now = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Conta_sem_senha_e_aceita()
    {
        // Arrange
        var user = NewUser();
        var context = NewContext();
        context.Users.Add(user);

        // Act
        await context.SaveChangesAsync(CancellationToken);

        // Assert
        var saved = await NewContext().Users.SingleAsync(CancellationToken);
        Assert.Equal(user.Id, saved.Id);
        Assert.Null(saved.PasswordHash);
    }

    [Fact]
    public async Task Duas_contas_com_o_mesmo_e_mail_normalizado_sao_recusadas()
    {
        // Arrange
        await SaveUserAsync("pessoa@example.com");
        var second = NewUser("pessoa@example.com");
        // Nome diferente, para a recusa vir do índice de e-mail e não do de nome.
        second.UserName = "outro";
        second.NormalizedUserName = "OUTRO";
        var context = NewContext();
        context.Users.Add(second);

        // Act
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync(CancellationToken));

        // Assert
        AssertUniqueViolation(exception.InnerException, "IX_USERS_NORMALIZED_EMAIL");
    }

    [Fact]
    public async Task Um_segundo_token_valido_na_mesma_sessao_e_recusado()
    {
        // Arrange
        var session = await SaveSessionAsync(NewHash());

        // Act
        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => InsertTokenAsync(session.Id, NewHash(), exchangedAt: null));

        // Assert
        AssertUniqueViolation(exception, "IX_REFRESH_TOKENS_SESSION_ID");
    }

    [Fact]
    public async Task Varios_tokens_ja_trocados_sao_aceitos_na_mesma_sessao()
    {
        // Arrange
        var session = await SaveSessionAsync(NewHash());

        // Act
        await InsertTokenAsync(session.Id, NewHash(), Now);
        await InsertTokenAsync(session.Id, NewHash(), Now);

        // Assert
        var tokens = await NewContext().RefreshTokens.Where(t => t.SessionId == session.Id).ToListAsync(CancellationToken);
        Assert.Equal(3, tokens.Count);
        Assert.Single(tokens, t => t.ExchangedAt is null);
    }

    [Fact]
    public async Task Dois_tokens_com_o_mesmo_hash_sao_recusados()
    {
        // Arrange
        var hash = NewHash();
        var first = await SaveSessionAsync(hash);
        var context = NewContext();
        context.Sessions.Add(Session.Start(first.UserId, hash, Now));

        // Act
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync(CancellationToken));

        // Assert
        AssertUniqueViolation(exception.InnerException, "IX_REFRESH_TOKENS_TOKEN_HASH");
    }

    [Fact]
    public async Task Sessao_gravada_e_lida_em_outro_contexto_volta_com_os_mesmos_valores()
    {
        // Arrange
        var hash = NewHash();
        var session = await SaveSessionAsync(hash);

        // Act
        var loaded = await LoadSessionAsync(NewContext(), session.Id);

        // Assert
        Assert.NotSame(session, loaded);
        Assert.Equal(session.Id, loaded.Id);
        Assert.Equal(session.UserId, loaded.UserId);
        Assert.Equal(Now, loaded.StartedAt);
        Assert.Equal(Now, loaded.LastUsedAt);
        Assert.Null(loaded.RevokedAt);
        Assert.Equal(session.ExpiresAt, loaded.ExpiresAt);
        var token = Assert.Single(loaded.Tokens);
        Assert.Equal(Assert.Single(session.Tokens).Id, token.Id);
        Assert.Equal(session.Id, token.SessionId);
        Assert.Equal(hash, token.TokenHash);
        Assert.Null(token.ExchangedAt);
    }

    [Fact]
    public async Task Troca_feita_numa_sessao_carregada_do_banco_e_gravada()
    {
        // Arrange
        var hash = NewHash();
        var newHash = NewHash();
        var session = await SaveSessionAsync(hash);
        var context = NewContext();
        var loaded = await LoadSessionAsync(context, session.Id);
        var later = Now + TimeSpan.FromHours(1);

        // Act
        var result = loaded.Exchange(hash, newHash, later);
        await context.SaveChangesAsync(CancellationToken);

        // Assert
        Assert.Equal(TokenExchange.Exchanged, result);
        var saved = await LoadSessionAsync(NewContext(), session.Id);
        Assert.Equal(later, saved.LastUsedAt);
        Assert.Equal(2, saved.Tokens.Count);
        Assert.Equal(later, Assert.Single(saved.Tokens, t => t.TokenHash.SequenceEqual(hash)).ExchangedAt);
        Assert.Null(Assert.Single(saved.Tokens, t => t.TokenHash.SequenceEqual(newHash)).ExchangedAt);
    }

    [Fact]
    public async Task Revogacao_de_uma_sessao_carregada_do_banco_e_gravada()
    {
        // Arrange
        var session = await SaveSessionAsync(NewHash());
        var context = NewContext();
        var loaded = await LoadSessionAsync(context, session.Id);
        var later = Now + TimeSpan.FromHours(1);

        // Act
        loaded.Revoke(later);
        await context.SaveChangesAsync(CancellationToken);

        // Assert
        var saved = await LoadSessionAsync(NewContext(), session.Id);
        Assert.Equal(later, saved.RevokedAt);
    }

    [Fact]
    public async Task Excluir_a_conta_exclui_as_sessoes_os_tokens_e_os_logins_dela_e_so_dela()
    {
        // Arrange
        var session = await SaveSessionAsync(NewHash(), "sai@example.com");
        var other = await SaveSessionAsync(NewHash(), "fica@example.com");
        await InsertTokenAsync(session.Id, NewHash(), Now);
        var context = NewContext();
        context.UserLogins.Add(new IdentityUserLogin<Guid>
        {
            LoginProvider = "provedor",
            ProviderKey = "chave",
            UserId = session.UserId,
        });
        await context.SaveChangesAsync(CancellationToken);

        // Act
        // Em SQL, para provar a cascata do banco e não a que o EF faz com o que está rastreado.
        await ExecuteAsync("""DELETE FROM "USERS" WHERE "ID" = @id""", new NpgsqlParameter("id", session.UserId));

        // Assert
        var after = NewContext();
        Assert.Equal(other.Id, (await after.Sessions.SingleAsync(CancellationToken)).Id);
        Assert.Equal(other.Id, (await after.RefreshTokens.SingleAsync(CancellationToken)).SessionId);
        Assert.Empty(await after.UserLogins.ToListAsync(CancellationToken));
    }

    private static byte[] NewHash() => RandomNumberGenerator.GetBytes(SHA256.HashSizeInBytes);

    private static void AssertUniqueViolation(Exception? exception, string constraint)
    {
        var postgres = Assert.IsType<PostgresException>(exception);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, postgres.SqlState);
        Assert.Equal(constraint, postgres.ConstraintName);
    }

    private static Task<Session> LoadSessionAsync(AuthDbContext context, Guid id) =>
        context.Sessions.Include(s => s.Tokens).SingleAsync(s => s.Id == id, CancellationToken);

    private async Task<Session> SaveSessionAsync(byte[] tokenHash, string email = "pessoa@example.com")
    {
        var user = await SaveUserAsync(email);
        var session = Session.Start(user.Id, tokenHash, Now);
        var context = NewContext();
        context.Sessions.Add(session);
        await context.SaveChangesAsync(CancellationToken);
        return session;
    }

    private Task InsertTokenAsync(Guid sessionId, byte[] hash, DateTimeOffset? exchangedAt) =>
        ExecuteAsync(
            """
            INSERT INTO "REFRESH_TOKENS" ("ID", "SESSION_ID", "TOKEN_HASH", "EXCHANGED_AT")
            VALUES (@id, @session, @hash, @exchanged)
            """,
            new NpgsqlParameter("id", Guid.NewGuid()),
            new NpgsqlParameter("session", sessionId),
            new NpgsqlParameter("hash", hash),
            new NpgsqlParameter("exchanged", NpgsqlTypes.NpgsqlDbType.TimestampTz)
            {
                Value = (object?)exchangedAt ?? DBNull.Value,
            });
}
