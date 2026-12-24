using System.Data.Common;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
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
        var commands = new CommandCounterStub();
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

    private static async Task AddAsync(ServiceProvider provider, Session session)
    {
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ISessionRepository>().AddAsync(session);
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

    private sealed class CommandCounterStub : DbCommandInterceptor
    {
        public int SessionLocks { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FOR UPDATE"))
            {
                SessionLocks++;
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
