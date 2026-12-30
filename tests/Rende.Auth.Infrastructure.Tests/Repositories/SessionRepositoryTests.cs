using System.Buffers.Binary;
using System.Data.Common;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Domain.Entities;
using Rende.Auth.Domain.Enums;
using Rende.Auth.Domain.ValueObjects;
using Rende.Auth.Infrastructure.Identity;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Infrastructure.Tests.Repositories;

[Collection("PostgreSQL")]
public sealed class SessionRepositoryTests : DatabaseTestBase
{
    private static readonly DateTimeOffset Start = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Instant = TimeSpan.FromMicroseconds(1);

    // Só impede o teste de ficar preso: estourado, ele falha.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private const string Email = "pessoa@example.com";
    private const string Password = "cavalo bateria grampo azul";
    private const string NewPassword = "cavalo bateria grampo verde";

    private readonly CommandInterceptorStub _commands = new();
    private readonly ServiceProvider _provider;

    // Roda depois de o hasher real conferir a senha.
    private Action? _afterVerification;

    public SessionRepositoryTests(PostgreSqlFixture fixture)
        : base(fixture) => _provider = BuildProvider();

    // Gravação e leitura

    [Fact]
    public async Task Sessao_aberta_e_gravada_com_o_token()
    {
        // Arrange
        var userId = (await SaveUserAsync()).Id;
        var token = RefreshTokenSecret.Generate();
        var session = Session.Start(userId, token.Hash, Start);

        // Act
        await AddAsync(session);

        // Assert
        var stored = await ReadSessionAsync(session.Id);
        Assert.Equal((userId, Start, Start, null), (stored.UserId, stored.StartedAt, stored.LastUsedAt, stored.RevokedAt));
        var storedToken = Assert.Single(stored.Tokens);
        Assert.Equal(token.Hash, storedToken.TokenHash);
        Assert.Null(storedToken.ExchangedAt);
    }

    [Fact]
    public async Task Token_desconhecido_devolve_null_e_a_mudanca_nao_roda()
    {
        // Arrange
        await OpenSessionAsync();
        var calls = 0;

        // Act
        var result = await ChangeAsync(RefreshTokenSecret.Generate(), _ =>
        {
            calls++;
            return new Owner(Guid.Empty);
        });

        // Assert
        Assert.Null(result);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task A_mudanca_roda_uma_vez_e_recebe_a_sessao_so_com_o_token_apresentado()
    {
        // Arrange
        var (session, first) = await OpenSessionAsync();
        var second = RefreshTokenSecret.Generate();
        await ChangeAsync(first, Exchange(first, second, Start));
        await ChangeAsync(second, Exchange(second, RefreshTokenSecret.Generate(), Start));
        var calls = 0;

        // Act
        var received = await ChangeAsync(second, loaded =>
        {
            calls++;
            return new Received(loaded.Id, loaded.UserId, [.. loaded.Tokens.Select(t => t.TokenHash)]);
        });

        // Assert
        Assert.Equal(1, calls);
        Assert.Equal((session.Id, session.UserId), (received!.SessionId, received.UserId));
        Assert.Equal(second.Hash, Assert.Single(received.TokenHashes));
    }

    // RN-09

    [Fact]
    public async Task Troca_e_gravada_o_token_novo_vale_e_o_antigo_nao()
    {
        // Arrange
        var (session, first) = await OpenSessionAsync();
        var second = RefreshTokenSecret.Generate();
        var now = Start + TimeSpan.FromHours(1);

        // Act
        var exchanged = await ChangeAsync(first, Exchange(first, second, now));
        var withOldToken = await ChangeAsync(first, Exchange(first, RefreshTokenSecret.Generate(), now));
        var withNewToken = await ChangeAsync(second, Exchange(second, RefreshTokenSecret.Generate(), now));

        // Assert
        Assert.Equal(new Outcome(TokenExchange.Exchanged, session.UserId, now + SessionRules.IdleLifetime), exchanged);
        Assert.Equal(TokenExchange.JustExchanged, withOldToken!.Exchange);
        Assert.Equal(TokenExchange.Exchanged, withNewToken!.Exchange);
        var stored = await ReadSessionAsync(session.Id);
        Assert.Equal(now, stored.LastUsedAt);
        Assert.Equal(3, stored.Tokens.Count);
        Assert.Equal(now, stored.Tokens.Single(t => t.TokenHash.SequenceEqual(first.Hash)).ExchangedAt);
        Assert.Equal(now, stored.Tokens.Single(t => t.TokenHash.SequenceEqual(second.Hash)).ExchangedAt);
    }

    [Fact]
    public async Task De_20_trocas_simultaneas_do_mesmo_token_uma_troca_e_o_token_valido_e_o_entregue()
    {
        // Arrange
        var (session, token) = await OpenSessionAsync();
        // As vinte são seguradas antes de ler a sessão, para disputarem a mesma linha.
        const int attempts = 20;
        _commands.BeforeSessionRead = GateFor(attempts);
        var candidates = Enumerable.Range(0, attempts).Select(_ => RefreshTokenSecret.Generate()).ToList();

        // Act
        var outcomes = await Task.WhenAll(candidates.Select(next => Task.Run(
            () => ChangeAsync(token, Exchange(token, next, Start)), CancellationToken)));

        // Assert
        Assert.Equal(1, outcomes.Count(o => o!.Exchange == TokenExchange.Exchanged));
        Assert.Equal(19, outcomes.Count(o => o!.Exchange == TokenExchange.JustExchanged));
        var delivered = candidates.Where((_, i) => outcomes[i]!.Exchange == TokenExchange.Exchanged).Single();
        var stored = await ReadSessionAsync(session.Id);
        Assert.Null(stored.RevokedAt);
        Assert.Equal(delivered.Hash, Assert.Single(stored.Tokens, t => t.ExchangedAt is null).TokenHash);
    }

    [Fact]
    public async Task Segunda_troca_no_meio_da_primeira_espera_a_trava_e_ve_o_token_ja_trocado()
    {
        // Arrange
        var (session, token) = await OpenSessionAsync();
        var delivered = RefreshTokenSecret.Generate();
        using var held = new HeldChange();
        var first = Task.Run(
            () => ChangeAsync(token, held.Wrap(Exchange(token, delivered, Start))), CancellationToken);
        await held.Entered;

        // Act
        var second = Task.Run(
            () => ChangeAsync(token, Exchange(token, RefreshTokenSecret.Generate(), Start)), CancellationToken);
        await WaitForLockWaiterAsync(second);
        held.Release();

        // Assert
        Assert.Equal(TokenExchange.Exchanged, (await first)!.Exchange);
        Assert.Equal(TokenExchange.JustExchanged, (await second)!.Exchange);
        var stored = await ReadSessionAsync(session.Id);
        Assert.Equal(delivered.Hash, Assert.Single(stored.Tokens, t => t.ExchangedAt is null).TokenHash);
    }

    [Fact]
    public async Task A_mudanca_so_roda_depois_da_trava_e_le_a_hora_desse_momento()
    {
        // Arrange
        var (session, token) = await OpenSessionAsync();
        var clock = new TimeProviderStub(Start + TimeSpan.FromHours(1));
        var released = Start + TimeSpan.FromHours(2);
        var calls = 0;

        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(CancellationToken);
        await using var lockRow = new NpgsqlCommand(
            """SELECT 1 FROM "SESSIONS" WHERE "ID" = @id FOR UPDATE""", connection, transaction);
        lockRow.Parameters.AddWithValue("id", session.Id);
        await lockRow.ExecuteScalarAsync(CancellationToken);

        // Act
        var change = Task.Run(
            () => ChangeAsync(token, loaded =>
            {
                calls++;
                var exchange = loaded.Exchange(token.Hash, RefreshTokenSecret.Generate().Hash, clock.GetUtcNow());
                return new Outcome(exchange, loaded.UserId, loaded.ExpiresAt);
            }),
            CancellationToken);
        await WaitForLockWaiterAsync(change);
        var callsWhileLocked = calls;
        clock.Now = released;
        await transaction.CommitAsync(CancellationToken);
        var outcome = await change;

        // Assert
        Assert.Equal(0, callsWhileLocked);
        Assert.Equal(1, calls);
        Assert.Equal(TokenExchange.Exchanged, outcome!.Exchange);
        Assert.Equal(released, (await ReadSessionAsync(session.Id)).LastUsedAt);
    }

    [Fact]
    public async Task Sessao_excluida_entre_a_busca_e_a_trava_devolve_null()
    {
        // Arrange
        var (session, token) = await OpenSessionAsync();
        var calls = 0;
        _commands.BeforeSessionRead = () => ExecuteAsync(
            """DELETE FROM "SESSIONS" WHERE "ID" = @id""", new NpgsqlParameter("id", session.Id));

        // Act
        var result = await ChangeAsync(token, _ =>
        {
            calls++;
            return new Owner(Guid.Empty);
        });

        // Assert
        Assert.Null(result);
        Assert.Equal(0, calls);
    }

    // RN-22

    [Fact]
    public async Task Erros_da_senha_atual_e_a_pausa_sao_gravados_na_sessao()
    {
        // Arrange
        var (session, token) = await OpenSessionAsync();

        // Act
        await ChangeAsync(token, Miss(Start));
        var afterFirst = await ReadSessionAsync(session.Id);

        for (var miss = 2; miss <= SessionRules.MaxPasswordFailures; miss++)
        {
            await ChangeAsync(token, Miss(Start));
        }

        var afterLast = await ReadSessionAsync(session.Id);

        // Assert
        Assert.Equal((1, null), (afterFirst.PasswordFailures, afterFirst.PasswordPausedUntil));
        Assert.Equal(
            (0, Start + SessionRules.PasswordPause), (afterLast.PasswordFailures, afterLast.PasswordPausedUntil));
    }

    // RN-10

    [Fact]
    public async Task Reuso_depois_de_10_segundos_grava_a_revogacao_e_o_token_mais_novo_para_de_valer()
    {
        // Arrange
        var (session, first) = await OpenSessionAsync();
        var second = RefreshTokenSecret.Generate();
        await ChangeAsync(first, Exchange(first, second, Start));
        var now = Start + SessionRules.ReuseGracePeriod + Instant;

        // Act
        var reused = await ChangeAsync(first, Exchange(first, RefreshTokenSecret.Generate(), now));
        var newest = await ChangeAsync(second, Exchange(second, RefreshTokenSecret.Generate(), now));

        // Assert
        Assert.Equal(TokenExchange.Reused, reused!.Exchange);
        Assert.Equal(TokenExchange.SessionEnded, newest!.Exchange);
        Assert.Equal(now, (await ReadSessionAsync(session.Id)).RevokedAt);
    }

    [Fact]
    public async Task Reapresentado_em_10_segundos_exatos_nao_revoga_a_sessao()
    {
        // Arrange
        var (session, first) = await OpenSessionAsync();
        await ChangeAsync(first, Exchange(first, RefreshTokenSecret.Generate(), Start));
        var now = Start + SessionRules.ReuseGracePeriod;

        // Act
        var outcome = await ChangeAsync(first, Exchange(first, RefreshTokenSecret.Generate(), now));

        // Assert
        Assert.Equal(TokenExchange.JustExchanged, outcome!.Exchange);
        var stored = await ReadSessionAsync(session.Id);
        Assert.Null(stored.RevokedAt);
        Assert.Equal(2, stored.Tokens.Count);
    }

    // RN-11 junto com a RN-09

    [Fact]
    public async Task Saida_no_meio_de_uma_troca_espera_a_trava_e_deixa_a_sessao_revogada()
    {
        // Arrange
        var (session, token) = await OpenSessionAsync();
        var next = RefreshTokenSecret.Generate();
        var logoutAt = Start + TimeSpan.FromSeconds(1);
        using var held = new HeldChange();
        var exchange = Task.Run(
            () => ChangeAsync(token, held.Wrap(Exchange(token, next, Start))), CancellationToken);
        await held.Entered;

        // Act
        var logout = Task.Run(() => ChangeAsync(token, Revoke(logoutAt)), CancellationToken);
        await WaitForLockWaiterAsync(logout);
        held.Release();

        // Assert
        Assert.Equal(TokenExchange.Exchanged, (await exchange)!.Exchange);
        Assert.Equal(session.UserId, (await logout)!.UserId);
        Assert.Equal(logoutAt, (await ReadSessionAsync(session.Id)).RevokedAt);
        var afterwards = await ChangeAsync(next, Exchange(next, RefreshTokenSecret.Generate(), logoutAt));
        Assert.Equal(TokenExchange.SessionEnded, afterwards!.Exchange);
    }

    [Fact]
    public async Task Troca_no_meio_de_uma_saida_espera_a_trava_e_ve_a_sessao_encerrada()
    {
        // Arrange
        var (session, token) = await OpenSessionAsync();
        using var held = new HeldChange();
        var logout = Task.Run(() => ChangeAsync(token, held.Wrap(Revoke(Start))), CancellationToken);
        await held.Entered;

        // Act
        var exchange = Task.Run(
            () => ChangeAsync(token, Exchange(token, RefreshTokenSecret.Generate(), Start)), CancellationToken);
        await WaitForLockWaiterAsync(exchange);
        held.Release();

        // Assert
        Assert.Equal(session.UserId, (await logout)!.UserId);
        Assert.Equal(TokenExchange.SessionEnded, (await exchange)!.Exchange);
        var stored = await ReadSessionAsync(session.Id);
        Assert.Equal(Start, stored.RevokedAt);
        Assert.Null(Assert.Single(stored.Tokens).ExchangedAt);
    }

    // Abertura com a conta travada (RN-23)

    [Fact]
    public async Task Sessao_e_gravada_quando_o_carimbo_da_conta_e_o_conferido()
    {
        // Arrange
        var userId = await SaveUserWithStampAsync("carimbo-conferido");
        var session = Session.Start(userId, RefreshTokenSecret.Generate().Hash, Start);

        // Act
        var added = await TryAddAsync(session, "carimbo-conferido");

        // Assert
        Assert.True(added);
        Assert.Equal(userId, (await ReadSessionAsync(session.Id)).UserId);
    }

    [Theory]
    [InlineData("carimbo-novo", "carimbo-conferido")]
    [InlineData("carimbo-novo", null)]
    [InlineData(null, "carimbo-conferido")]
    public async Task Carimbo_diferente_do_da_conta_nao_grava_a_sessao(string? stored, string? verified)
    {
        // Arrange
        var userId = await SaveUserWithStampAsync(stored);
        var session = Session.Start(userId, RefreshTokenSecret.Generate().Hash, Start);

        // Act
        var added = await TryAddAsync(session, verified);

        // Assert
        Assert.False(added);
        Assert.Equal(0, await NewContext().Sessions.CountAsync(CancellationToken));
        Assert.Equal(0, await NewContext().RefreshTokens.CountAsync(CancellationToken));
    }

    [Fact]
    public async Task Conta_que_nao_existe_nao_grava_a_sessao()
    {
        // Arrange
        var session = Session.Start(Guid.NewGuid(), RefreshTokenSecret.Generate().Hash, Start);

        // Act
        var added = await TryAddAsync(session, null);

        // Assert
        Assert.False(added);
        Assert.Equal(0, await NewContext().Sessions.CountAsync(CancellationToken));
    }

    // A mudança de um campo comum não barra a chave estrangeira da sessão nova: só o FOR UPDATE faz a abertura esperar.
    [Fact]
    public async Task Abertura_espera_a_trava_da_conta_e_le_o_carimbo_novo()
    {
        // Arrange
        var userId = await SaveUserWithStampAsync("carimbo-conferido");
        var session = Session.Start(userId, RefreshTokenSecret.Generate().Hash, Start);
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(CancellationToken);
        await using var changeStamp = new NpgsqlCommand(
            """UPDATE "USERS" SET "SECURITY_STAMP" = 'carimbo-novo' WHERE "ID" = @id""", connection, transaction);
        changeStamp.Parameters.AddWithValue("id", userId);
        await changeStamp.ExecuteNonQueryAsync(CancellationToken);

        // Act
        var adding = Task.Run(() => TryAddAsync(session, "carimbo-conferido"), CancellationToken);
        await WaitForLockWaiterAsync(adding);
        await transaction.CommitAsync(CancellationToken);
        var added = await adding;

        // Assert
        Assert.False(added);
        Assert.Equal(0, await NewContext().Sessions.CountAsync(CancellationToken));
    }

    // Conta e sessões juntas (RN-21)

    [Fact]
    public async Task Troca_de_senha_grava_a_senha_o_token_novo_e_o_fim_das_outras_sessoes()
    {
        // Arrange
        var account = await CreateAccountAsync();
        var (session, token) = await OpenSessionForAsync(account, Start);
        var (other, otherToken) = await OpenSessionForAsync(account, Start);
        var (stranger, _) = await OpenSessionForAsync(await CreateAccountAsync("outra@example.com"), Start);
        var before = await ReadUserAsync(account.Id);
        var next = RefreshTokenSecret.Generate();
        var now = Start + TimeSpan.FromHours(1);
        var hash = await HashAsync(NewPassword);

        // Act
        var change = await ChangeAccountAsync(token, ReplacePassword(token, next, hash, now));

        // Assert
        Assert.Equal(new AccountChange<Changed>(new Changed(null), 1), change);
        var stored = await ReadSessionAsync(session.Id);
        Assert.Equal((Start, now, null), (stored.StartedAt, stored.LastUsedAt, stored.RevokedAt));
        Assert.Equal(next.Hash, Assert.Single(stored.Tokens, t => t.ExchangedAt is null).TokenHash);
        Assert.Equal(now, (await ReadSessionAsync(other.Id)).RevokedAt);
        Assert.Null((await ReadSessionAsync(stranger.Id)).RevokedAt);
        var after = await ReadUserAsync(account.Id);
        Assert.Equal(hash.Value, after.PasswordHash);
        Assert.Equal(220_000u, ReadIterations(after.PasswordHash!));
        Assert.NotEqual(before.SecurityStamp, after.SecurityStamp);
        Assert.NotEqual(before.ConcurrencyStamp, after.ConcurrencyStamp);
        Assert.Null(await AuthenticateAsync(Email, Password));
        Assert.Equal(account.Id, (await AuthenticateAsync(Email, NewPassword))!.Id);
        var fromOther = await ChangeAsync(otherToken, Exchange(otherToken, RefreshTokenSecret.Generate(), now));
        Assert.Equal(TokenExchange.SessionEnded, fromOther!.Exchange);
    }

    // RN-22: as duas contagens são separadas.
    [Fact]
    public async Task Troca_de_senha_nao_mexe_na_contagem_nem_no_bloqueio_do_login()
    {
        // Arrange
        var (session, token) = await OpenSessionAsync();
        await ExecuteAsync(
            """UPDATE "USERS" SET "ACCESS_FAILED_COUNT" = 3, "LOCKOUT_END" = @until""",
            new NpgsqlParameter("until", Start + TimeSpan.FromMinutes(5)));
        var next = RefreshTokenSecret.Generate();

        // Act
        await ChangeAccountAsync(token, ReplacePassword(token, next, new PasswordHash("hash-novo"), Start));

        // Assert
        var user = await ReadUserAsync(session.UserId);
        Assert.Equal("hash-novo", user.PasswordHash);
        Assert.Equal((3, Start + TimeSpan.FromMinutes(5)), (user.AccessFailedCount, user.LockoutEnd!.Value));
    }

    [Fact]
    public async Task Token_desconhecido_na_mudanca_da_conta_devolve_null_e_ela_nao_roda()
    {
        // Arrange
        await OpenSessionAsync();
        var calls = 0;

        // Act
        var change = await ChangeAccountAsync(RefreshTokenSecret.Generate(), (_, _) =>
        {
            calls++;
            return new Changed(null);
        });

        // Assert
        Assert.Null(change);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Sessao_excluida_antes_da_trava_da_conta_devolve_null_na_mudanca_da_conta()
    {
        // Arrange
        var (session, token) = await OpenSessionAsync();
        var calls = 0;
        _commands.BeforeAccountLock = () => ExecuteAsync(
            """DELETE FROM "SESSIONS" WHERE "ID" = @id""", new NpgsqlParameter("id", session.Id));

        // Act
        var change = await ChangeAccountAsync(token, (_, _) =>
        {
            calls++;
            return new Changed(null);
        });

        // Assert
        Assert.Null(change);
        Assert.Equal(0, calls);
    }

    // RN-23, senha mudada por fora

    [Fact]
    public async Task Carimbo_mudado_por_fora_durante_a_conferencia_chega_a_mudanca()
    {
        // Arrange
        var account = await CreateAccountAsync();
        var (_, token) = await OpenSessionForAsync(account, Start);
        using var held = new HeldChange();
        _afterVerification = held.Hold;
        var checking = Task.Run(() => CheckPasswordAsync(account.Id, Password), CancellationToken);
        await held.Entered;
        await ExecuteAsync("""UPDATE "USERS" SET "SECURITY_STAMP" = 'carimbo-mudado-por-fora'""");
        held.Release();
        var check = await checking;
        var before = await SnapshotAsync();

        // Act
        var change = await ChangeAccountAsync(token, (_, locked) => new Stamp(locked.CredentialStamp));

        // Assert
        Assert.Equal(account.CredentialStamp, check!.CredentialStamp);
        Assert.Equal("carimbo-mudado-por-fora", change!.Result.Value);
        Assert.Equal(before, await SnapshotAsync());
    }

    // RN-23, tudo ou nada

    [Theory]
    [InlineData("""BEFORE INSERT ON "REFRESH_TOKENS" FOR EACH ROW""")] // o token novo
    [InlineData("""BEFORE UPDATE ON "REFRESH_TOKENS" FOR EACH ROW""")] // o token trocado
    [InlineData("""BEFORE UPDATE ON "SESSIONS" FOR EACH ROW WHEN (NEW."REVOKED_AT" IS NULL)""")] // esta sessão
    [InlineData("""BEFORE UPDATE OF "PASSWORD_HASH" ON "USERS" FOR EACH ROW""")] // a senha
    [InlineData("""BEFORE UPDATE ON "SESSIONS" FOR EACH ROW WHEN (NEW."REVOKED_AT" IS NOT NULL)""")] // as outras
    public async Task Falha_em_qualquer_gravacao_da_troca_nao_muda_nada(string moment)
    {
        // Arrange
        var account = await CreateAccountAsync();
        var (_, token) = await OpenSessionForAsync(account, Start);
        await OpenSessionForAsync(account, Start);
        var hash = await HashAsync(NewPassword);
        var before = await SnapshotAsync();
        await ExecuteAsync(
            $"""
            CREATE FUNCTION fail() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'falha do teste';
            END $$;
            CREATE TRIGGER fail {moment}
                EXECUTE FUNCTION fail();
            """);

        // Act
        var exception = await Record.ExceptionAsync(() => ChangeAccountAsync(
            token,
            ReplacePassword(token, RefreshTokenSecret.Generate(), hash, Start + TimeSpan.FromHours(1))));

        // Assert
        Assert.Contains("falha do teste", exception!.ToString(), StringComparison.Ordinal);
        Assert.Equal(before, await SnapshotAsync());
        Assert.NotNull(await AuthenticateAsync(Email, Password));
    }

    // RN-23, travas

    [Fact]
    public async Task A_conta_e_travada_antes_da_sessao()
    {
        // Arrange
        var (session, token) = await OpenSessionAsync();
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(CancellationToken);
        await using var lockRow = new NpgsqlCommand(
            """SELECT 1 FROM "USERS" WHERE "ID" = @id FOR UPDATE""", connection, transaction);
        lockRow.Parameters.AddWithValue("id", session.UserId);
        await lockRow.ExecuteScalarAsync(CancellationToken);
        var calls = 0;

        // Act
        var change = Task.Run(
            () => ChangeAccountAsync(token, (loaded, _) =>
            {
                calls++;
                return new Changed(loaded.FindRefusal(token.Hash, Start));
            }),
            CancellationToken);
        await WaitForLockWaiterAsync(change);
        var callsWhileLocked = calls;
        // Com a troca parada na conta, a sessão está livre: a renovação passa.
        var renewal = await ChangeAsync(token, Exchange(token, RefreshTokenSecret.Generate(), Start))
            .WaitAsync(Limit, CancellationToken);
        await transaction.CommitAsync(CancellationToken);

        // Assert
        Assert.Equal(0, callsWhileLocked);
        Assert.Equal(TokenExchange.Exchanged, renewal!.Exchange);
        Assert.Equal(TokenExchange.JustExchanged, (await change)!.Result.Refusal);
    }

    [Fact]
    public async Task Troca_de_senha_no_meio_de_uma_renovacao_da_mesma_sessao_ve_o_token_ja_trocado()
    {
        // Arrange
        var (session, token) = await OpenSessionAsync();
        var delivered = RefreshTokenSecret.Generate();
        using var held = new HeldChange();
        var renewal = Task.Run(
            () => ChangeAsync(token, held.Wrap(Exchange(token, delivered, Start))), CancellationToken);
        await held.Entered;

        // Act
        var change = Task.Run(
            () => ChangeAccountAsync(
                token,
                ReplacePassword(token, RefreshTokenSecret.Generate(), new PasswordHash("hash-novo"), Start)),
            CancellationToken);
        await WaitForLockWaiterAsync(change);
        held.Release();

        // Assert
        Assert.Equal(TokenExchange.Exchanged, (await renewal)!.Exchange);
        Assert.Equal(TokenExchange.JustExchanged, (await change)!.Result.Refusal);
        Assert.Null((await ReadUserAsync(session.UserId)).PasswordHash);
        var stored = await ReadSessionAsync(session.Id);
        Assert.Equal(delivered.Hash, Assert.Single(stored.Tokens, t => t.ExchangedAt is null).TokenHash);
    }

    // D-16: com um filtro de validade no fim das sessões, a que vence durante a espera seria pulada e continuaria viva.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Troca_espera_a_renovacao_de_outro_aparelho_e_encerra_a_sessao_renovada(bool expiresDuringTheWait)
    {
        // Arrange
        var userId = (await SaveUserAsync()).Id;
        var (_, token) = await OpenSessionForAsync(userId, null, Start + TimeSpan.FromDays(1));
        var (other, otherToken) = await OpenSessionForAsync(userId, null, Start);
        var expiry = Start + SessionRules.IdleLifetime;
        var renewedAt = expiry - Instant;
        var changedAt = expiresDuringTheWait ? expiry + TimeSpan.FromSeconds(1) : renewedAt;
        var renewed = RefreshTokenSecret.Generate();
        using var held = new HeldChange();
        var renewal = Task.Run(
            () => ChangeAsync(otherToken, held.Wrap(Exchange(otherToken, renewed, renewedAt))), CancellationToken);
        await held.Entered;

        // Act
        var change = Task.Run(
            () => ChangeAccountAsync(
                token,
                ReplacePassword(token, RefreshTokenSecret.Generate(), new PasswordHash("hash-novo"), changedAt)),
            CancellationToken);
        await WaitForLockWaiterAsync(change);
        held.Release();

        // Assert
        Assert.Equal(TokenExchange.Exchanged, (await renewal)!.Exchange);
        Assert.Equal(1, (await change)!.OtherSessionsEnded);
        Assert.Equal(changedAt, (await ReadSessionAsync(other.Id)).RevokedAt);
        var afterwards = await ChangeAsync(renewed, Exchange(renewed, RefreshTokenSecret.Generate(), changedAt));
        Assert.Equal(TokenExchange.SessionEnded, afterwards!.Exchange);
    }

    [Fact]
    public async Task De_duas_trocas_simultaneas_de_aparelhos_diferentes_uma_troca_e_a_outra_ve_a_sessao_encerrada()
    {
        // Arrange
        var (first, firstToken) = await OpenSessionAsync();
        var (second, secondToken) = await OpenSessionForAsync(first.UserId, null, Start);
        // As duas são seguradas antes da trava da conta, para disputarem.
        _commands.BeforeAccountLock = GateFor(2);

        // Act
        var changes = await Task.WhenAll(
            Task.Run(
                () => ChangeAccountAsync(firstToken, ReplacePassword(
                    firstToken, RefreshTokenSecret.Generate(), new PasswordHash("hash-do-primeiro"), Start)),
                CancellationToken),
            Task.Run(
                () => ChangeAccountAsync(secondToken, ReplacePassword(
                    secondToken, RefreshTokenSecret.Generate(), new PasswordHash("hash-do-segundo"), Start)),
                CancellationToken));

        // Assert
        var winner = Assert.Single(changes, c => c!.Result.Refusal is null);
        var loser = Assert.Single(changes, c => c!.Result.Refusal == TokenExchange.SessionEnded);
        Assert.Equal((1, 0), (winner!.OtherSessionsEnded, loser!.OtherSessionsEnded));
        var firstWon = winner == changes[0];
        Assert.Equal(
            firstWon ? "hash-do-primeiro" : "hash-do-segundo", (await ReadUserAsync(first.UserId)).PasswordHash);
        Assert.Null((await ReadSessionAsync(firstWon ? first.Id : second.Id)).RevokedAt);
        Assert.Equal(Start, (await ReadSessionAsync(firstWon ? second.Id : first.Id)).RevokedAt);
    }

    // RN-22

    [Fact]
    public async Task De_20_erros_simultaneos_quatro_erram_um_pausa_e_quinze_encontram_a_pausa()
    {
        // Arrange
        var (session, token) = await OpenSessionAsync();
        const int attempts = 20;
        _commands.BeforeAccountLock = GateFor(attempts);

        // Act
        var changes = await Task.WhenAll(Enumerable.Range(0, attempts).Select(_ => Task.Run(
            () => ChangeAccountAsync(token, (loaded, _) => Miss(Start)(loaded)), CancellationToken)));

        // Assert
        var results = changes.Select(c => c!.Result.Result).ToList();
        Assert.Equal(4, results.Count(r => r == PasswordAttempt.Wrong));
        Assert.Equal(1, results.Count(r => r == PasswordAttempt.WrongAndPaused));
        Assert.Equal(15, results.Count(r => r == PasswordAttempt.Paused));
        var stored = await ReadSessionAsync(session.Id);
        Assert.Equal((0, Start + SessionRules.PasswordPause), (stored.PasswordFailures, stored.PasswordPausedUntil));
    }

    [Fact]
    public async Task Senha_certa_conferida_depois_de_gravada_a_pausa_e_recusada()
    {
        // Arrange
        var account = await CreateAccountAsync();
        var (_, token) = await OpenSessionForAsync(account, Start);
        using var held = new HeldChange();
        _afterVerification = held.Hold;
        var checking = Task.Run(() => CheckPasswordAsync(account.Id, Password), CancellationToken);
        await held.Entered;
        for (var miss = 0; miss < SessionRules.MaxPasswordFailures; miss++)
        {
            await ChangeAccountAsync(token, (loaded, _) => Miss(Start)(loaded));
        }

        held.Release();
        var check = await checking;

        // Act
        var change = await ChangeAccountAsync(
            token, (loaded, _) => new Attempt(loaded.AttemptPassword(check!.Matches, Start)));

        // Assert
        Assert.True(check!.Matches);
        Assert.Equal(PasswordAttempt.Paused, change!.Result.Result);
    }

    // RN-24

    [Fact]
    public async Task Sair_de_todos_encerra_todas_as_sessoes_da_conta_e_conta_so_as_que_valiam()
    {
        // Arrange
        var now = Start + TimeSpan.FromDays(10);
        var userId = await SaveUserWithStampAsync("carimbo-que-fica");
        var (current, token) = await OpenSessionForAsync(userId, "carimbo-que-fica", now);
        var (valid, _) = await OpenSessionForAsync(userId, "carimbo-que-fica", now);
        var (expired, _) = await OpenSessionForAsync(userId, "carimbo-que-fica", Start);
        var (revoked, revokedToken) = await OpenSessionForAsync(userId, "carimbo-que-fica", now);
        await ChangeAsync(revokedToken, Revoke(now - TimeSpan.FromHours(1)));
        var (stranger, _) = await OpenSessionForAsync(
            (await SaveUserAsync("outra@example.com")).Id, null, now);
        var user = await ReadUserAsync(userId);

        // Act
        var change = await ChangeAccountAsync(token, LogoutAll(token, now));

        // Assert
        Assert.Equal(new AccountChange<Changed>(new Changed(null), 1), change);
        Assert.Equal(now, (await ReadSessionAsync(current.Id)).RevokedAt);
        Assert.Equal(now, (await ReadSessionAsync(valid.Id)).RevokedAt);
        Assert.Equal(now, (await ReadSessionAsync(expired.Id)).RevokedAt);
        Assert.Equal(now - TimeSpan.FromHours(1), (await ReadSessionAsync(revoked.Id)).RevokedAt);
        Assert.Null((await ReadSessionAsync(stranger.Id)).RevokedAt);
        var after = await ReadUserAsync(userId);
        Assert.Equal(
            (user.PasswordHash, user.SecurityStamp, user.ConcurrencyStamp),
            (after.PasswordHash, after.SecurityStamp, after.ConcurrencyStamp));
    }

    [Theory]
    [InlineData(0, 0)] // vence neste instante
    [InlineData(1, 1)] // vence um instante depois
    public async Task A_quantidade_encerrada_conta_a_sessao_que_ainda_nao_venceu(int instantsLeft, int counted)
    {
        // Arrange
        var now = Start + SessionRules.IdleLifetime;
        var userId = (await SaveUserAsync()).Id;
        var (_, token) = await OpenSessionForAsync(userId, null, now);
        var (other, _) = await OpenSessionForAsync(userId, null, Start + (instantsLeft * Instant));

        // Act
        var change = await ChangeAccountAsync(token, LogoutAll(token, now));

        // Assert
        Assert.Equal(counted, change!.OtherSessionsEnded);
        Assert.Equal(now, (await ReadSessionAsync(other.Id)).RevokedAt);
    }

    [Theory]
    [InlineData(10, TokenExchange.JustExchanged)]
    [InlineData(11, TokenExchange.Reused)]
    public async Task Token_ja_trocado_nao_encerra_as_outras_sessoes(int secondsLater, TokenExchange refusal)
    {
        // Arrange
        var (session, token) = await OpenSessionAsync();
        var (other, _) = await OpenSessionForAsync(session.UserId, null, Start);
        await ChangeAsync(token, Exchange(token, RefreshTokenSecret.Generate(), Start));
        var now = Start + TimeSpan.FromSeconds(secondsLater);

        // Act
        var change = await ChangeAccountAsync(token, LogoutAll(token, now));

        // Assert
        Assert.Equal(new AccountChange<Changed>(new Changed(refusal), 0), change);
        Assert.Null((await ReadSessionAsync(other.Id)).RevokedAt);
        // Só o reuso encerra, e só a própria sessão, também quando o resultado é recusa (RN-10).
        Assert.Equal(
            refusal == TokenExchange.Reused ? now : (DateTimeOffset?)null,
            (await ReadSessionAsync(session.Id)).RevokedAt);
    }

    // Mesmo escopo

    [Fact]
    public async Task Segunda_chamada_no_mesmo_escopo_ve_a_revogacao_gravada_por_outra_conexao()
    {
        // Arrange
        var userId = (await SaveUserAsync()).Id;
        var token = RefreshTokenSecret.Generate();
        await using var scope = _provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ISessionRepository>();
        await repository.AddAsync(Session.Start(userId, token.Hash, Start), null);
        await repository.ChangeByTokenAsync(token.Hash, session => new Owner(session.UserId));
        await ChangeAsync(token, Revoke(Start));

        // Act
        var seen = await repository.ChangeByTokenAsync(
            token.Hash, Exchange(token, RefreshTokenSecret.Generate(), Start));

        // Assert
        Assert.Equal(TokenExchange.SessionEnded, seen!.Exchange);
    }

    [Fact]
    public async Task Segunda_chamada_no_mesmo_escopo_ve_a_troca_gravada_por_outra_conexao()
    {
        // Arrange
        var userId = (await SaveUserAsync()).Id;
        var token = RefreshTokenSecret.Generate();
        var session = Session.Start(userId, token.Hash, Start);
        await using var scope = _provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ISessionRepository>();
        await repository.AddAsync(session, null);
        var usedAt = Start + TimeSpan.FromHours(1);
        await ChangeAsync(token, Exchange(token, RefreshTokenSecret.Generate(), usedAt));

        // Act
        var seen = await repository.ChangeByTokenAsync(
            token.Hash, Exchange(token, RefreshTokenSecret.Generate(), usedAt));

        // Assert
        Assert.Equal(TokenExchange.JustExchanged, seen!.Exchange);
        Assert.Equal(usedAt + SessionRules.IdleLifetime, seen.ExpiresAt);
    }

    // Falha e isolamento

    [Fact]
    public async Task Excecao_dentro_da_mudanca_nao_grava_nada_nem_na_gravacao_seguinte()
    {
        // Arrange
        var (session, token) = await OpenSessionAsync();
        await using var scope = _provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ISessionRepository>();

        // Act
        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => repository.ChangeByTokenAsync<Owner>(token.Hash, loaded =>
            {
                loaded.Exchange(token.Hash, RefreshTokenSecret.Generate().Hash, Start + TimeSpan.FromHours(1));
                loaded.Revoke(Start);
                throw new NotSupportedException("Falha de propósito.");
            }));
        // O que a mudança deixou pela metade não pode ir junto na próxima gravação do mesmo escopo.
        await repository.AddAsync(Session.Start(session.UserId, RefreshTokenSecret.Generate().Hash, Start), null);

        // Assert
        Assert.Equal("Falha de propósito.", exception.Message);
        var stored = await ReadSessionAsync(session.Id);
        Assert.Equal((Start, null), (stored.LastUsedAt, stored.RevokedAt));
        var storedToken = Assert.Single(stored.Tokens);
        Assert.Equal(token.Hash, storedToken.TokenHash);
        Assert.Null(storedToken.ExchangedAt);
    }

    [Fact]
    public async Task Outra_sessao_da_mesma_conta_nao_fica_bloqueada_nem_e_afetada()
    {
        // Arrange
        var (session, token) = await OpenSessionAsync();
        var otherToken = RefreshTokenSecret.Generate();
        var other = Session.Start(session.UserId, otherToken.Hash, Start);
        await AddAsync(other);
        using var held = new HeldChange();
        var logout = Task.Run(() => ChangeAsync(token, held.Wrap(Revoke(Start))), CancellationToken);
        await held.Entered;

        // Act
        // Com a primeira sessão ainda travada.
        var outcome = await Task.Run(
                () => ChangeAsync(otherToken, Exchange(otherToken, RefreshTokenSecret.Generate(), Start)),
                CancellationToken)
            .WaitAsync(Limit, CancellationToken);
        held.Release();
        await logout;

        // Assert
        Assert.Equal(TokenExchange.Exchanged, outcome!.Exchange);
        Assert.Null((await ReadSessionAsync(other.Id)).RevokedAt);
        Assert.Equal(Start, (await ReadSessionAsync(session.Id)).RevokedAt);
    }

    [Fact]
    public async Task No_banco_fica_so_o_hash_do_token()
    {
        // Arrange
        var (_, first) = await OpenSessionAsync();
        var second = RefreshTokenSecret.Generate();

        // Act
        await ChangeAsync(first, Exchange(first, second, Start));

        // Assert
        var rows = string.Join('\n', await QueryAsync(
            """
            SELECT row_to_json(u)::text FROM "USERS" u
            UNION ALL SELECT row_to_json(l)::text FROM "USER_LOGINS" l
            UNION ALL SELECT row_to_json(s)::text FROM "SESSIONS" s
            UNION ALL SELECT row_to_json(t)::text FROM "REFRESH_TOKENS" t
            """));

        foreach (var token in new[] { first, second })
        {
            Assert.Contains(Convert.ToHexString(token.Hash), rows, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(token.Value, rows, StringComparison.Ordinal);
            // Numa coluna bytea, o texto apareceria em hexadecimal.
            Assert.DoesNotContain(
                Convert.ToHexString(Encoding.UTF8.GetBytes(token.Value)), rows, StringComparison.OrdinalIgnoreCase);
        }
    }

    public override void Dispose()
    {
        _provider.Dispose();
        base.Dispose();
    }

    // A composição real, com o interceptor por cima.
    private ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(ConnectionString);
        services.AddScoped<IPasswordHasher<AuthUser>>(provider => new PasswordHasherStub(
            new PasswordHasher<AuthUser>(provider.GetRequiredService<IOptions<PasswordHasherOptions>>()),
            () => _afterVerification?.Invoke()));
        services.ConfigureDbContext<AuthDbContext>(options => options.AddInterceptors(_commands));

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    // Um escopo por chamada, como um pedido: contexto e conexão próprios.
    private async Task AddAsync(Session session) => Assert.True(await TryAddAsync(session, null));

    private async Task<bool> TryAddAsync(Session session, string? credentialStamp)
    {
        await using var scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISessionRepository>()
            .AddAsync(session, credentialStamp);
    }

    private async Task<Guid> SaveUserWithStampAsync(string? stamp)
    {
        var user = NewUser();
        user.SecurityStamp = stamp;
        var context = NewContext();
        context.Users.Add(user);
        await context.SaveChangesAsync(CancellationToken);

        return user.Id;
    }

    private async Task<TResult?> ChangeAsync<TResult>(RefreshTokenSecret token, Func<Session, TResult> change)
        where TResult : class
    {
        await using var scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISessionRepository>()
            .ChangeByTokenAsync(token.Hash, change);
    }

    private async Task<(Session Session, RefreshTokenSecret Token)> OpenSessionAsync()
    {
        var userId = (await SaveUserAsync()).Id;
        var token = RefreshTokenSecret.Generate();
        var session = Session.Start(userId, token.Hash, Start);
        await AddAsync(session);

        return (session, token);
    }

    private Task<Session> ReadSessionAsync(Guid id) =>
        NewContext().Sessions.AsNoTracking()
            .Include(s => s.Tokens)
            .SingleAsync(s => s.Id == id, CancellationToken);

    private static Func<Session, Outcome> Exchange(
        RefreshTokenSecret presented, RefreshTokenSecret next, DateTimeOffset now) =>
        session =>
        {
            var exchange = session.Exchange(presented.Hash, next.Hash, now);
            return new Outcome(exchange, session.UserId, session.ExpiresAt);
        };

    private static Func<Session, Attempt> Miss(DateTimeOffset now) =>
        session => new Attempt(session.AttemptPassword(matches: false, now));

    private static Func<Session, Owner> Revoke(DateTimeOffset now) =>
        session =>
        {
            session.Revoke(now);
            return new Owner(session.UserId);
        };

    private async Task<Account> CreateAccountAsync(string email = Email)
    {
        await using var scope = _provider.CreateAsyncScope();
        var account = await scope.ServiceProvider.GetRequiredService<IAccountService>()
            .CreateAsync(Parse(email), Password);

        return account!;
    }

    private async Task<Account?> AuthenticateAsync(string email, string password)
    {
        await using var scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAccountService>()
            .AuthenticateAsync(Parse(email), password);
    }

    private async Task<PasswordCheck?> CheckPasswordAsync(Guid accountId, string password)
    {
        await using var scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAccountService>()
            .CheckPasswordAsync(accountId, password);
    }

    private async Task<PasswordHash> HashAsync(string password)
    {
        await using var scope = _provider.CreateAsyncScope();
        return scope.ServiceProvider.GetRequiredService<IAccountService>().HashPassword(password);
    }

    private Task<(Session Session, RefreshTokenSecret Token)> OpenSessionForAsync(
        Account account, DateTimeOffset startedAt) =>
        OpenSessionForAsync(account.Id, account.CredentialStamp, startedAt);

    private async Task<(Session Session, RefreshTokenSecret Token)> OpenSessionForAsync(
        Guid userId, string? credentialStamp, DateTimeOffset startedAt)
    {
        var token = RefreshTokenSecret.Generate();
        var session = Session.Start(userId, token.Hash, startedAt);
        Assert.True(await TryAddAsync(session, credentialStamp));

        return (session, token);
    }

    private async Task<AccountChange<TResult>?> ChangeAccountAsync<TResult>(
        RefreshTokenSecret token, Func<Session, LockedAccount, TResult> change)
        where TResult : class
    {
        await using var scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISessionRepository>()
            .ChangeWithAccountAsync(token.Hash, change);
    }

    private static Func<Session, LockedAccount, Changed> ReplacePassword(
        RefreshTokenSecret presented, RefreshTokenSecret next, PasswordHash hash, DateTimeOffset now) =>
        (session, account) =>
        {
            var exchange = session.Exchange(presented.Hash, next.Hash, now);
            if (exchange != TokenExchange.Exchanged)
            {
                return new Changed(exchange);
            }

            account.ReplacePassword(hash, now);
            return new Changed(null);
        };

    private static Func<Session, LockedAccount, Changed> LogoutAll(
        RefreshTokenSecret presented, DateTimeOffset now) =>
        (session, account) =>
        {
            if (session.FindRefusal(presented.Hash, now) is { } refusal)
            {
                return new Changed(refusal);
            }

            session.Revoke(now);
            account.EndOtherSessions(now);
            return new Changed(null);
        };

    private Task<AuthUser> ReadUserAsync(Guid id) =>
        NewContext().Users.AsNoTracking().SingleAsync(u => u.Id == id, CancellationToken);

    // Tudo o que a troca grava, linha a linha.
    private async Task<List<string>> SnapshotAsync() =>
        [.. (await QueryAsync(
            """
            SELECT row_to_json(u)::text FROM "USERS" u
            UNION ALL SELECT row_to_json(s)::text FROM "SESSIONS" s
            UNION ALL SELECT row_to_json(t)::text FROM "REFRESH_TOKENS" t
            """)).Order(StringComparer.Ordinal)];

    private static EmailAddress Parse(string email)
    {
        Assert.True(EmailAddress.TryCreate(email, out var parsed));
        return parsed;
    }

    // Formato V3 do hasher do Identity: um byte de versão, o PRF e as iterações, em big-endian.
    private static uint ReadIterations(string hash) =>
        BinaryPrimitives.ReadUInt32BigEndian(Convert.FromBase64String(hash).AsSpan(5));

    // Espera o PostgreSQL mostrar uma conexão parada numa trava deste banco. Sem a trava, quem devia esperar termina,
    // e o teste falha.
    private async Task WaitForLockWaiterAsync(Task shouldWait)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
        limit.CancelAfter(Limit);
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(limit.Token);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'",
            connection);

        while ((long)(await command.ExecuteScalarAsync(limit.Token))! == 0)
        {
            Assert.False(shouldWait.IsCompleted, "A segunda chamada não esperou a trava.");
        }
    }

    private sealed record Outcome(TokenExchange Exchange, Guid UserId, DateTimeOffset ExpiresAt);

    private sealed record Owner(Guid UserId);

    private sealed record Attempt(PasswordAttempt Result);

    private sealed record Received(Guid SessionId, Guid UserId, IReadOnlyList<byte[]> TokenHashes);

    private sealed record Changed(TokenExchange? Refusal);

    private sealed record Stamp(string? Value);

    private sealed class TimeProviderStub(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    // Exceção à regra de não dublar o Identity, autorizada na spec: delega ao hasher real.
    private sealed class PasswordHasherStub(IPasswordHasher<AuthUser> real, Action afterVerification)
        : IPasswordHasher<AuthUser>
    {
        public string HashPassword(AuthUser user, string password) => real.HashPassword(user, password);

        public PasswordVerificationResult VerifyHashedPassword(
            AuthUser user, string hashedPassword, string providedPassword)
        {
            var result = real.VerifyHashedPassword(user, hashedPassword, providedPassword);
            afterVerification();
            return result;
        }
    }

    // Segura uma mudança dentro da transação, com a linha da sessão travada, até o teste soltar.
    private sealed class HeldChange : IDisposable
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _released = new();

        public Task Entered => _entered.Task.WaitAsync(Limit);

        public void Release() => _released.Set();

        // Avisa que chegou e segura quem chamou.
        public void Hold()
        {
            _entered.TrySetResult();
            Assert.True(_released.Wait(Limit), "O teste não soltou a chamada.");
        }

        public Func<Session, T> Wrap<T>(Func<Session, T> change) =>
            session =>
            {
                var result = change(session);
                Hold();
                return result;
            };

        // Se o teste falhar no meio, a chamada presa termina em vez de segurar o banco.
        public void Dispose() => _released.Set();
    }

    private sealed class CommandInterceptorStub : DbCommandInterceptor
    {
        // Roda antes da consulta que lê a linha da sessão, que é a que a trava.
        public Func<Task>? BeforeSessionRead { get; set; }

        public Func<Task>? BeforeAccountLock { get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (BeforeSessionRead is not null && command.CommandText.Contains("FROM \"SESSIONS\""))
            {
                await BeforeSessionRead();
            }

            if (BeforeAccountLock is not null
                && command.CommandText.Contains("FROM \"USERS\"") && command.CommandText.Contains("FOR UPDATE"))
            {
                await BeforeAccountLock();
            }

            return result;
        }
    }
}
