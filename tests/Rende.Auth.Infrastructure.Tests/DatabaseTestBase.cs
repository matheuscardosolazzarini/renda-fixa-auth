using Microsoft.EntityFrameworkCore;
using Npgsql;
using Rende.Auth.Infrastructure.Identity;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Infrastructure.Tests;

public abstract class DatabaseTestBase : IDisposable
{
    private readonly PostgreSqlFixture _fixture;
    protected string ConnectionString { get; }
    private readonly DbContextOptions<AuthDbContext> _options;
    private readonly List<AuthDbContext> _contexts = [];

    // Cria um banco próprio para o teste, copiado do modelo com as migrations aplicadas.
    protected DatabaseTestBase(PostgreSqlFixture fixture)
    {
        _fixture = fixture;
        ConnectionString = fixture.CreateDatabase();
        _options = new DbContextOptionsBuilder<AuthDbContext>()
            .UseNpgsql(ConnectionString)
            .Options;
    }

    protected static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    // Abre um contexto novo (sem change tracker) sobre o mesmo banco do teste.
    protected AuthDbContext NewContext()
    {
        var context = new AuthDbContext(_options);
        _contexts.Add(context);
        return context;
    }

    // Uma conta mínima, sem senha: a que o login externo teria (RN-19).
    protected static AuthUser NewUser(string email = "pessoa@example.com") => new()
    {
        Id = Guid.NewGuid(),
        UserName = email,
        NormalizedUserName = email.ToUpperInvariant(),
        Email = email,
        NormalizedEmail = email.ToUpperInvariant(),
    };

    protected async Task<AuthUser> SaveUserAsync(string email = "pessoa@example.com")
    {
        var user = NewUser(email);
        var context = NewContext();
        context.Users.Add(user);
        await context.SaveChangesAsync(CancellationToken);
        return user;
    }

    protected async Task<List<string>> QueryAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(CancellationToken);

        var values = new List<string>();
        while (await reader.ReadAsync(CancellationToken))
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    protected async Task ExecuteAsync(string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddRange(parameters);
        await command.ExecuteNonQueryAsync(CancellationToken);
    }

    // Segura cada chamada até todas chegarem. O prazo só impede o teste de ficar preso: estourado, ele falha.
    protected static Func<Task> GateFor(int participants)
    {
        var arrived = 0;
        var everyone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        return () =>
        {
            if (Interlocked.Increment(ref arrived) == participants)
            {
                everyone.SetResult();
            }

            return everyone.Task.WaitAsync(TimeSpan.FromSeconds(30));
        };
    }

    public virtual void Dispose()
    {
        foreach (var context in _contexts)
        {
            context.Dispose();
        }

        _fixture.DropDatabase(ConnectionString);

        GC.SuppressFinalize(this);
    }
}
