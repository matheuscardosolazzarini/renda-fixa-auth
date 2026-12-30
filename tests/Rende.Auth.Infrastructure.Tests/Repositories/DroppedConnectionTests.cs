using System.Data.Common;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Domain.Entities;
using Rende.Auth.Domain.Enums;
using Rende.Auth.Infrastructure.Identity;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Infrastructure.Tests.Repositories;

// O que se repete e o que não se repete: só a conexão já aberta que o servidor ou a rede derrubou.
[Collection("PostgreSQL")]
public sealed class DroppedConnectionTests(PostgreSqlFixture fixture) : DatabaseTestBase(fixture)
{
    private static readonly DateTimeOffset Start = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly List<ServiceProvider> _providers = [];

    [Fact]
    public async Task Queda_no_meio_da_transacao_repete_a_troca_e_so_um_token_fica_valido()
    {
        // Arrange
        var provider = BuildProvider(ConnectionString);
        var token = await OpenSessionAsync(provider);
        var next = RefreshTokenSecret.Generate();
        var calls = 0;

        // Act: a linha já está travada, e a gravação encontra a conexão encerrada.
        var result = await ChangeAsync(provider, token, session =>
        {
            var exchange = session.Exchange(token.Hash, next.Hash, Start);
            if (++calls == 1)
            {
                Assert.True(PostgreSqlFixture.DropConnections(ConnectionString) > 0);
            }

            return new Outcome(exchange);
        });

        // Assert
        Assert.Equal(2, calls);
        Assert.Equal(TokenExchange.Exchanged, result!.Exchange);
        var stored = await ReadTokensAsync();
        Assert.Equal(2, stored.Count);
        Assert.Equal(next.Hash, Assert.Single(stored, t => t.ExchangedAt is null).TokenHash);
    }

    [Fact]
    public async Task Queda_em_todas_as_tentativas_desiste_na_terceira_sem_mudar_a_sessao()
    {
        // Arrange
        var provider = BuildProvider(ConnectionString);
        var token = await OpenSessionAsync(provider);
        var calls = 0;

        // Act
        var exception = await Record.ExceptionAsync(() => ChangeAsync(provider, token, session =>
        {
            calls++;
            session.Exchange(token.Hash, RefreshTokenSecret.Generate().Hash, Start);
            PostgreSqlFixture.DropConnections(ConnectionString);
            return new Outcome(TokenExchange.Exchanged);
        }));

        // Assert
        Assert.NotNull(exception);
        Assert.Equal(3, calls);
        Assert.Null(Assert.Single(await ReadTokensAsync()).ExchangedAt);
    }

    // O banco devolve o erro na primeira gravação e aceita a segunda.
    [Theory]
    [InlineData("57P01")] // encerrada pelo administrador, como num reinício
    [InlineData("57P02")] // queda do servidor
    [InlineData("57P05")] // ociosa por tempo demais
    public async Task Conexao_encerrada_pelo_servidor_e_repetida(string sqlState)
    {
        // Arrange
        var provider = BuildProvider(ConnectionString);
        var userId = (await SaveUserAsync()).Id;
        await FailFirstInsertAsync(sqlState);

        // Act
        await AddAsync(provider, Session.Start(userId, RefreshTokenSecret.Generate().Hash, Start));

        // Assert
        Assert.Equal(2, await CountAttemptsAsync());
        Assert.Single(await ReadTokensAsync());
    }

    // Quase todos o Npgsql chama de passageiros: aqui não se repete o que não é conexão derrubada.
    [Theory]
    [InlineData("40001")] // falha de serialização
    [InlineData("40P01")] // impasse
    [InlineData("53300")] // conexões demais
    [InlineData("55P03")] // trava não obtida
    [InlineData("57014")] // consulta cancelada
    [InlineData("57P03")] // o banco ainda não aceita conexões
    [InlineData("23505")] // e-mail ou chave repetida
    public async Task Falha_que_nao_e_de_conexao_nao_e_repetida(string sqlState)
    {
        // Arrange
        var provider = BuildProvider(ConnectionString);
        var userId = (await SaveUserAsync()).Id;
        await FailFirstInsertAsync(sqlState);

        // Act
        var exception = await Record.ExceptionAsync(
            () => AddAsync(provider, Session.Start(userId, RefreshTokenSecret.Generate().Hash, Start)));

        // Assert
        Assert.Contains(
            Chain(exception), inner => inner is PostgresException postgres && postgres.SqlState == sqlState);
        Assert.Equal(1, await CountAttemptsAsync());
    }

    // O prazo da leitura e da escrita comuns o Npgsql entrega como TimeoutException; no aperto de mão TLS e na escrita
    // direta, o erro do socket chega dentro de um IOException.
    [Theory]
    [InlineData(SocketError.TimedOut, 1)]
    [InlineData(SocketError.ConnectionReset, 2)]
    [InlineData(null, 2)] // fim do fluxo, sem erro de socket
    public async Task Erro_de_rede_so_nao_se_repete_quando_e_tempo_esgotado(SocketError? error, int attempts)
    {
        // Arrange
        var provider = BuildProvider(ConnectionString);
        var token = await OpenSessionAsync(provider);
        var network = error is { } code
            ? new IOException("falha do teste", new SocketException((int)code))
            : new IOException("falha do teste");
        var calls = 0;

        // Act: a primeira tentativa falha.
        await Record.ExceptionAsync(() => ChangeAsync(provider, token, _ => ++calls == 1
            ? throw new NpgsqlException("falha do teste", network)
            : new Outcome(TokenExchange.Exchanged)));

        // Assert
        Assert.Equal(attempts, calls);
    }

    // Com o banco travado, cada tentativa esperaria o prazo inteiro outra vez.
    [Fact]
    public async Task Tempo_esgotado_nao_e_repetido()
    {
        // Arrange
        var commands = new SessionLockCounterStub();
        var slow = new NpgsqlConnectionStringBuilder(ConnectionString) { CommandTimeout = 1 }.ConnectionString;
        var provider = BuildProvider(slow, commands);
        var token = await OpenSessionAsync(provider);
        await using var holder = new NpgsqlConnection(ConnectionString);
        await holder.OpenAsync(CancellationToken);
        await using var transaction = await holder.BeginTransactionAsync(CancellationToken);
        await using var hold = new NpgsqlCommand("""SELECT 1 FROM "SESSIONS" FOR UPDATE""", holder, transaction);
        await hold.ExecuteNonQueryAsync(CancellationToken);

        // Act
        var exception = await Record.ExceptionAsync(
            () => ChangeAsync(provider, token, _ => new Outcome(TokenExchange.Exchanged)));

        // Assert
        Assert.NotNull(exception);
        Assert.Contains(Chain(exception), inner => inner is TimeoutException);
        Assert.Equal(1, commands.SessionLocks);
    }

    [Fact]
    public async Task Banco_que_nao_aceita_a_conexao_nao_e_repetido()
    {
        // Arrange
        var connections = new ConnectionCounterStub();
        var provider = BuildProvider(
            "Host=127.0.0.1;Port=1;Database=nenhum;Username=nenhum;Password=nenhum;Timeout=5", connections);

        // Act
        var exception = await Record.ExceptionAsync(
            () => ChangeAsync(provider, RefreshTokenSecret.Generate(), _ => new Outcome(TokenExchange.Exchanged)));

        // Assert
        Assert.NotNull(exception);
        Assert.Equal(1, connections.Attempts);
    }

    // RN-23: a abertura que o banco confirmou e cuja resposta se perdeu não pode virar 500 nem abrir outra sessão.

    [Fact]
    public async Task Abertura_com_a_confirmacao_perdida_devolve_true_e_grava_uma_sessao_so()
    {
        // Arrange
        var transactions = new TransactionDropStub();
        var provider = BuildProvider(ConnectionString, transactions);
        var userId = (await SaveUserAsync()).Id;
        var token = RefreshTokenSecret.Generate();
        transactions.LoseNextCommitReply = true;

        // Act
        var added = await AddAsync(provider, Session.Start(userId, token.Hash, Start));

        // Assert
        Assert.True(added);
        Assert.Equal(2, transactions.Started);
        Assert.Equal(token.Hash, Assert.Single(await ReadTokensAsync()).TokenHash);
        Assert.Single(await QueryAsync("""SELECT "ID"::text FROM "SESSIONS" """));
    }

    [Fact]
    public async Task Duas_quedas_seguidas_a_primeira_depois_do_commit_ainda_devolvem_true()
    {
        // Arrange: a segunda queda é na trava da conta, antes de a repetição perguntar pelo token.
        var transactions = new TransactionDropStub();
        var accountLock = new AccountLockDropStub();
        var provider = BuildProvider(ConnectionString, transactions, accountLock);
        var userId = (await SaveUserAsync()).Id;
        var token = RefreshTokenSecret.Generate();
        transactions.LoseNextCommitReply = true;
        accountLock.DropOnAttempt = 2;

        // Act
        var added = await AddAsync(provider, Session.Start(userId, token.Hash, Start));

        // Assert
        Assert.True(added);
        Assert.Equal(3, accountLock.Attempts);
        Assert.Equal(token.Hash, Assert.Single(await ReadTokensAsync()).TokenHash);
    }

    [Fact]
    public async Task Queda_antes_do_commit_da_abertura_repete_e_grava_uma_vez()
    {
        // Arrange
        var transactions = new TransactionDropStub();
        var provider = BuildProvider(ConnectionString, transactions);
        var userId = (await SaveUserAsync()).Id;
        var token = RefreshTokenSecret.Generate();
        transactions.DropNextCommit = true;

        // Act
        var added = await AddAsync(provider, Session.Start(userId, token.Hash, Start));

        // Assert
        Assert.True(added);
        Assert.Equal(2, transactions.Started);
        Assert.Equal(token.Hash, Assert.Single(await ReadTokensAsync()).TokenHash);
    }

    // A credencial mudou depois de a sessão ter sido gravada: a abertura já tinha dado certo.
    [Fact]
    public async Task Repeticao_reconhece_a_sessao_gravada_antes_de_comparar_o_carimbo()
    {
        // Arrange
        var transactions = new TransactionDropStub
        {
            AfterLostReply = () => ExecuteAsync("""UPDATE "USERS" SET "SECURITY_STAMP" = 'carimbo-novo'"""),
        };
        var provider = BuildProvider(ConnectionString, transactions);
        var userId = (await SaveUserAsync()).Id;
        transactions.LoseNextCommitReply = true;

        // Act
        var added = await AddAsync(provider, Session.Start(userId, RefreshTokenSecret.Generate().Hash, Start));

        // Assert
        Assert.True(added);
        Assert.Single(await ReadTokensAsync());
    }

    // RN-23: a troca de senha que o banco confirmou e cuja resposta se perdeu responde o que ela fez.
    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 3)] // a segunda queda é na trava da conta, antes de a repetição perguntar pelo token
    public async Task Troca_de_senha_com_a_confirmacao_perdida_devolve_o_resultado_dela(bool dropsTwice, int attempts)
    {
        // Arrange
        string? hashWhenDropped = null;
        var transactions = new TransactionDropStub
        {
            AfterLostReply = async () => hashWhenDropped = await ReadPasswordHashAsync(),
        };
        var accountLock = new AccountLockDropStub();
        var provider = BuildProvider(ConnectionString, transactions, accountLock);
        var token = await OpenTwoSessionsAsync(provider);
        var next = RefreshTokenSecret.Generate();
        var replace = ReplacePassword(token, next);
        var opened = accountLock.Attempts;
        var calls = 0;
        transactions.LoseNextCommitReply = true;
        accountLock.DropOnAttempt = dropsTwice ? opened + 2 : 0;

        // Act
        var change = await ChangeAccountAsync(provider, token, (session, account) =>
        {
            calls++;
            return replace(session, account);
        });

        // Assert
        // A queda foi depois de confirmada a gravação: a senha nova já estava no banco.
        Assert.Equal("hash-novo", hashWhenDropped);
        Assert.Equal(attempts, accountLock.Attempts - opened);
        Assert.Equal(1, calls);
        Assert.Equal(new AccountChange<Outcome>(new Outcome(TokenExchange.Exchanged), 1), change);
        Assert.Equal(Convert.ToHexStringLower(next.Hash), Assert.Single(await ReadValidTokenHashesAsync()));
        // Um pedido novo com o cookie antigo encontra o token trocado, sem contar erro.
        var again = await ChangeAccountAsync(provider, token, (session, _) =>
            session.FindRefusal(token.Hash, Start) is { } refusal
                ? new Outcome(refusal)
                : throw new InvalidOperationException("O token antigo voltou a valer."));
        Assert.Equal(TokenExchange.JustExchanged, again!.Result.Exchange);
    }

    [Fact]
    public async Task Queda_antes_do_commit_da_troca_de_senha_repete_e_grava_uma_vez()
    {
        // Arrange
        var transactions = new TransactionDropStub();
        var provider = BuildProvider(ConnectionString, transactions);
        var token = await OpenTwoSessionsAsync(provider);
        var next = RefreshTokenSecret.Generate();
        var replace = ReplacePassword(token, next);
        var received = new List<LockedAccount>();
        transactions.DropNextCommit = true;

        // Act
        var change = await ChangeAccountAsync(provider, token, (session, account) =>
        {
            received.Add(account);
            return replace(session, account);
        });

        // Assert
        Assert.Equal(2, received.Count);
        Assert.NotSame(received[0], received[1]);
        Assert.Equal(new AccountChange<Outcome>(new Outcome(TokenExchange.Exchanged), 1), change);
        Assert.Equal("hash-novo", await ReadPasswordHashAsync());
        Assert.Equal(3, (await ReadTokensAsync()).Count);
        Assert.Equal(Convert.ToHexStringLower(next.Hash), Assert.Single(await ReadValidTokenHashesAsync()));
    }

    // Sem token novo, a repetição não reconhece a própria saída: responde como sessão encerrada, com o mesmo efeito.
    [Fact]
    public async Task Sair_de_todos_com_a_confirmacao_perdida_termina_com_todas_as_sessoes_encerradas()
    {
        // Arrange
        var transactions = new TransactionDropStub();
        var provider = BuildProvider(ConnectionString, transactions);
        var token = await OpenTwoSessionsAsync(provider);
        var calls = 0;
        transactions.LoseNextCommitReply = true;

        // Act
        var change = await ChangeAccountAsync(provider, token, (session, account) =>
        {
            calls++;

            if (session.FindRefusal(token.Hash, Start) is { } refusal)
            {
                return new Outcome(refusal);
            }

            session.Revoke(Start);
            account.EndOtherSessions(Start);
            return new Outcome(TokenExchange.Exchanged);
        });

        // Assert
        Assert.Equal(2, calls);
        Assert.Equal(new AccountChange<Outcome>(new Outcome(TokenExchange.SessionEnded), 0), change);
        Assert.Empty(await ReadValidTokenHashesAsync());
    }

    public override void Dispose()
    {
        foreach (var provider in _providers)
        {
            provider.Dispose();
        }

        base.Dispose();
    }

    private static IEnumerable<Exception> Chain(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            yield return exception;
        }
    }

    // A composição do serviço, com a estratégia de repetição que ele usa.
    private ServiceProvider BuildProvider(string connectionString, params IInterceptor[] interceptors)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(connectionString);
        services.ConfigureDbContext<AuthDbContext>(options => options.AddInterceptors(interceptors));
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        _providers.Add(provider);

        return provider;
    }

    private static async Task<bool> AddAsync(
        ServiceProvider provider, Session session, string? credentialStamp = null)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISessionRepository>()
            .AddAsync(session, credentialStamp);
    }

    private static async Task<Outcome?> ChangeAsync(
        ServiceProvider provider, RefreshTokenSecret token, Func<Session, Outcome> change)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISessionRepository>()
            .ChangeByTokenAsync(token.Hash, change);
    }

    private async Task<RefreshTokenSecret> OpenSessionAsync(ServiceProvider provider)
    {
        var userId = (await SaveUserAsync()).Id;
        var token = RefreshTokenSecret.Generate();
        await AddAsync(provider, Session.Start(userId, token.Hash, Start));

        return token;
    }

    // Duas sessões da mesma conta; devolve o token da primeira.
    private async Task<RefreshTokenSecret> OpenTwoSessionsAsync(ServiceProvider provider)
    {
        var userId = (await SaveUserAsync()).Id;
        var token = RefreshTokenSecret.Generate();
        await AddAsync(provider, Session.Start(userId, token.Hash, Start));
        await AddAsync(provider, Session.Start(userId, RefreshTokenSecret.Generate().Hash, Start));

        return token;
    }

    private static async Task<AccountChange<Outcome>?> ChangeAccountAsync(
        ServiceProvider provider, RefreshTokenSecret token, Func<Session, LockedAccount, Outcome> change)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISessionRepository>()
            .ChangeWithAccountAsync(token.Hash, change);
    }

    private static Func<Session, LockedAccount, Outcome> ReplacePassword(
        RefreshTokenSecret token, RefreshTokenSecret next) =>
        (session, account) =>
        {
            var exchange = session.Exchange(token.Hash, next.Hash, Start);
            if (exchange == TokenExchange.Exchanged)
            {
                account.ReplacePassword(new PasswordHash("hash-novo"), Start);
            }

            return new Outcome(exchange);
        };

    private async Task<string> ReadPasswordHashAsync() =>
        Assert.Single(await QueryAsync("""SELECT "PASSWORD_HASH" FROM "USERS" """));

    // O que um cookie ainda usa: o token não trocado de uma sessão não encerrada.
    private Task<List<string>> ReadValidTokenHashesAsync() => QueryAsync(
        """
        SELECT encode(t."TOKEN_HASH", 'hex') FROM "REFRESH_TOKENS" t
        JOIN "SESSIONS" s ON s."ID" = t."SESSION_ID"
        WHERE t."EXCHANGED_AT" IS NULL AND s."REVOKED_AT" IS NULL
        """);

    // Sem pool: a queda encerra também as conexões que o próprio teste tinha guardado.
    private async Task<List<RefreshToken>> ReadTokensAsync()
    {
        var unpooled = new NpgsqlConnectionStringBuilder(ConnectionString) { Pooling = false }.ConnectionString;
        await using var context = new AuthDbContext(
            new DbContextOptionsBuilder<AuthDbContext>().UseNpgsql(unpooled).Options);

        return await context.RefreshTokens.AsNoTracking().ToListAsync(CancellationToken);
    }

    // A sequência não volta atrás com a transação: conta quantas vezes a gravação chegou ao banco.
    private Task FailFirstInsertAsync(string sqlState) => ExecuteAsync(
        $"""
        CREATE SEQUENCE attempts;
        CREATE FUNCTION fail_first() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF nextval('attempts') = 1 THEN RAISE EXCEPTION 'falha do teste' USING ERRCODE = '{sqlState}'; END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER fail_first BEFORE INSERT ON "SESSIONS" FOR EACH ROW EXECUTE FUNCTION fail_first();
        """);

    private async Task<long> CountAttemptsAsync() =>
        long.Parse(
            Assert.Single(await QueryAsync("SELECT last_value::text FROM attempts")),
            System.Globalization.CultureInfo.InvariantCulture);

    private sealed record Outcome(TokenExchange Exchange);

    // Só a trava da sessão: a abertura, que prepara o teste, trava a conta.
    private sealed class SessionLockCounterStub : DbCommandInterceptor
    {
        public int SessionLocks { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"SESSIONS\"") && command.CommandText.Contains("FOR UPDATE"))
            {
                SessionLocks++;
            }

            return ValueTask.FromResult(result);
        }
    }

    // O erro de uma conexão que cai na hora, antes de o banco confirmar ou com a confirmação já feita.
    private sealed class TransactionDropStub : DbTransactionInterceptor
    {
        public int Started { get; private set; }

        public bool DropNextCommit { get; set; }

        public bool LoseNextCommitReply { get; set; }

        public Func<Task>? AfterLostReply { get; init; }

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result,
            CancellationToken cancellationToken = default)
        {
            Started++;
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            if (DropNextCommit)
            {
                DropNextCommit = false;
                throw Dropped();
            }

            return ValueTask.FromResult(result);
        }

        public override async Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (!LoseNextCommitReply)
            {
                return;
            }

            LoseNextCommitReply = false;

            if (AfterLostReply is not null)
            {
                await AfterLostReply();
            }

            throw Dropped();
        }

        public static NpgsqlException Dropped() => new("falha do teste", new EndOfStreamException());
    }

    private sealed class AccountLockDropStub : DbCommandInterceptor
    {
        public int Attempts { get; private set; }

        public int DropOnAttempt { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"USERS\"") && command.CommandText.Contains("FOR UPDATE")
                && ++Attempts == DropOnAttempt)
            {
                throw TransactionDropStub.Dropped();
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class ConnectionCounterStub : DbConnectionInterceptor
    {
        public int Attempts { get; private set; }

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            Attempts++;
            return ValueTask.FromResult(result);
        }
    }
}
