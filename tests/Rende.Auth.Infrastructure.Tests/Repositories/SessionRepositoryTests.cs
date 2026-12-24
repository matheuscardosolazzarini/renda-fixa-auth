using System.Data.Common;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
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

    private readonly CommandInterceptorStub _commands = new();
    private readonly ServiceProvider _provider;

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

    // Mesmo escopo

    [Fact]
    public async Task Segunda_chamada_no_mesmo_escopo_ve_a_revogacao_gravada_por_outra_conexao()
    {
        // Arrange
        var userId = (await SaveUserAsync()).Id;
        var token = RefreshTokenSecret.Generate();
        await using var scope = _provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ISessionRepository>();
        await repository.AddAsync(Session.Start(userId, token.Hash, Start));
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
        await repository.AddAsync(session);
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
        await repository.AddAsync(Session.Start(session.UserId, RefreshTokenSecret.Generate().Hash, Start));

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
        services.ConfigureDbContext<AuthDbContext>(options => options.AddInterceptors(_commands));

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    // Um escopo por chamada, como um pedido: contexto e conexão próprios.
    private async Task AddAsync(Session session)
    {
        await using var scope = _provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ISessionRepository>().AddAsync(session);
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

    private static Func<Session, Owner> Revoke(DateTimeOffset now) =>
        session =>
        {
            session.Revoke(now);
            return new Owner(session.UserId);
        };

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
            Assert.False(shouldWait.IsCompleted, "A segunda chamada não esperou a trava da sessão.");
        }
    }

    private sealed record Outcome(TokenExchange Exchange, Guid UserId, DateTimeOffset ExpiresAt);

    private sealed record Owner(Guid UserId);

    private sealed record Received(Guid SessionId, Guid UserId, IReadOnlyList<byte[]> TokenHashes);

    private sealed class TimeProviderStub(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    // Segura uma mudança dentro da transação, com a linha da sessão travada, até o teste soltar.
    private sealed class HeldChange : IDisposable
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _released = new();

        public Task Entered => _entered.Task.WaitAsync(Limit);

        public void Release() => _released.Set();

        public Func<Session, T> Wrap<T>(Func<Session, T> change) =>
            session =>
            {
                var result = change(session);
                _entered.SetResult();
                Assert.True(_released.Wait(Limit), "O teste não soltou a mudança.");
                return result;
            };

        // Se o teste falhar no meio, a chamada presa termina em vez de segurar o banco.
        public void Dispose() => _released.Set();
    }

    private sealed class CommandInterceptorStub : DbCommandInterceptor
    {
        // Roda antes da consulta que lê a linha da sessão, que é a que a trava.
        public Func<Task>? BeforeSessionRead { get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (BeforeSessionRead is not null && command.CommandText.Contains("FROM \"SESSIONS\""))
            {
                await BeforeSessionRead();
            }

            return result;
        }
    }
}
