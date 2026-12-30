using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Infrastructure.Identity;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-23 por HTTP: pedidos de verdade, cada um com a própria conexão, segurados na trava até todos chegarem.
public abstract class ConcurrencyTestBase : ApiTestBase
{
    protected ConcurrencyTestBase(PostgreSqlFixture postgres)
        : base(postgres)
    {
        // Sem isto, o 429 seria o do limite por IP.
        Settings[PasswordChangeLimitKey] = "1000";
        Settings["RateLimiting:LoginsPerMinute"] = "1000";
        Settings["RateLimiting:RequestsPerMinute"] = "10000";
        ConfigureServices = services =>
            services.ConfigureDbContext<AuthDbContext>(options => options.AddInterceptors(Gate));
    }

    private protected LockGateStub Gate { get; } = new();

    // Um aparelho por item, cada um com a própria sessão.
    protected async Task<string[]> OpenDevicesAsync(int count, string password)
    {
        var logins = await Task.WhenAll(Enumerable.Range(0, count).Select(_ => LoginAsync(password: password)));

        return [.. logins.Select(login =>
        {
            Assert.Equal(200, (int)login.StatusCode);
            return TokenFrom(login);
        })];
    }

    protected static int[] Statuses(params HttpResponseMessage[] responses) =>
        [.. responses.Select(response => (int)response.StatusCode)];

    protected static string HashOf(string token) => Convert.ToHexString(RefreshTokenSecret.HashOf(token));

    // O que ainda serve a um cookie: o token não trocado de cada sessão não encerrada.
    protected async Task<List<string>> ReadValidTokenHashesAsync() =>
        [.. (await ReadSessionsAsync())
            .Where(session => session.RevokedAt is null)
            .Select(session => Convert.ToHexString(
                Assert.Single(session.Tokens, token => token.ExchangedAt is null).TokenHash))
            .Order(StringComparer.Ordinal)];

    // O PostgreSQL descarrega as estatísticas de uma conexão com atraso, mas sempre antes de o processo dela sair:
    // encerrar todas as conexões do banco do teste, esperando que saiam, faz a contagem estar completa na leitura.
    protected async Task<long> CountDeadlocksAsync()
    {
        PostgreSqlFixture.DropConnections(ConnectionString);
        await using var connection = await OpenUnpooledAsync();
        await using var command = new NpgsqlCommand(
            "SELECT deadlocks FROM pg_stat_database WHERE datname = current_database()", connection);

        return (long)(await command.ExecuteScalarAsync(CancellationToken))!;
    }

    protected async Task<NpgsqlConnection> OpenUnpooledAsync()
    {
        var unpooled = new NpgsqlConnectionStringBuilder(ConnectionString) { Pooling = false }.ConnectionString;
        var connection = new NpgsqlConnection(unpooled);
        await connection.OpenAsync(CancellationToken);

        return connection;
    }

    // Espera o PostgreSQL mostrar tantas conexões paradas numa trava deste banco. Se quem devia esperar terminar antes,
    // o teste falha.
    protected async Task WaitForLockWaitersAsync(int count, Task shouldWait)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        await using var connection = await OpenUnpooledAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'",
            connection);

        while ((long)(await command.ExecuteScalarAsync(limit.Token))! < count)
        {
            Assert.False(shouldWait.IsCompleted, "Um pedido não esperou a trava.");
        }
    }

    // Fechada, segura quem vai travar a conta e, com HoldSessions, também quem vai travar uma sessão.
    private protected sealed class LockGateStub : DbCommandInterceptor
    {
        // Só impede o teste de ficar preso: estourado, ele falha.
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

        private readonly SemaphoreSlim _arrivals = new(0);
        private volatile TaskCompletionSource _released = new();
        private volatile bool _closed;
        private volatile bool _holdSessions;

        public bool HoldSessions
        {
            set => _holdSessions = value;
        }

        public void Close()
        {
            _holdSessions = false;
            _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _closed = true;
        }

        // Quem chegar daqui em diante passa; quem já está parado continua até o Open.
        public void StopHolding() => _closed = false;

        public void Open()
        {
            StopHolding();
            _released.TrySetResult();
        }

        public async Task ArrivedAsync(int count)
        {
            for (var arrival = 0; arrival < count; arrival++)
            {
                Assert.True(await _arrivals.WaitAsync(Limit, CancellationToken), "Um pedido não chegou à trava.");
            }
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            var sql = command.CommandText;

            if (_closed && sql.Contains("FOR UPDATE")
                && (sql.Contains("FROM \"USERS\"") || (_holdSessions && sql.Contains("FROM \"SESSIONS\""))))
            {
                var released = _released;
                _arrivals.Release();
                await released.Task.WaitAsync(Limit, cancellationToken);
            }

            return result;
        }
    }
}
