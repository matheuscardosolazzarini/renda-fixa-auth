using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Rende.Auth.Application;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.Passwords;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Application.UseCases;
using Rende.Auth.Domain.Enums;
using Rende.Auth.Domain.ValueObjects;
using Rende.Auth.Infrastructure;
using Rende.Auth.Infrastructure.Repositories;
using Rende.Auth.Infrastructure.Security;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Infrastructure.Tests.Identity;

// As linhas são gravadas em SQL, no formato da A1: o modelo de hoje já conhece as colunas novas.
[Collection("PostgreSQL")]
public sealed class AddPasswordChangePauseMigrationTests(PostgreSqlFixture fixture) : DatabaseTestBase(fixture)
{
    private static readonly DateTimeOffset Login = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);

    // A contagem, o fim da pausa e a revogação de cada sessão.
    private const string SessionState =
        """
        SELECT "PASSWORD_FAILED_COUNT"::text || ' ' || COALESCE("PASSWORD_PAUSED_UNTIL"::text, 'sem pausa') || ' '
            || COALESCE("REVOKED_AT"::text, 'aberta') FROM "SESSIONS"
        """;

    [Fact]
    public async Task Depois_da_migracao_as_sessoes_da_a1_seguem_abertas_sem_erro_de_senha_nem_pausa_e_renovam()
    {
        // Arrange
        await MigrateAsync("InitialCreate");
        var columnsBefore = await SessionColumnsAsync();
        var userId = await InsertUserAsync();
        var token = RefreshTokenSecret.Generate();
        await InsertSessionAsync(userId, token.Hash);
        await InsertSessionAsync(userId, RefreshTokenSecret.Generate().Hash);

        // Act
        await MigrateAsync();
        var states = await QueryAsync(SessionState);
        var renewal = await new SessionRepository(NewContext()).ChangeByTokenAsync(
            token.Hash,
            session => new Renewal(session.Exchange(
                token.Hash, RefreshTokenSecret.Generate().Hash, Login + TimeSpan.FromDays(1))));

        // Assert
        Assert.DoesNotContain(columnsBefore, column => column.StartsWith("PASSWORD_", StringComparison.Ordinal));
        Assert.Equal(["0 sem pausa aberta", "0 sem pausa aberta"], states);
        Assert.Equal(TokenExchange.Exchanged, renewal!.Exchange);
    }

    // A imagem da A1, que não conhece as colunas, continua gravando sessões no banco já migrado.
    [Fact]
    public async Task Depois_da_migracao_a_sessao_gravada_sem_as_colunas_novas_comeca_sem_erro_de_senha_nem_pausa()
    {
        // Arrange
        await MigrateAsync("InitialCreate");
        var userId = await InsertUserAsync();
        await MigrateAsync();

        // Act
        await InsertSessionAsync(userId, RefreshTokenSecret.Generate().Hash);

        // Assert
        Assert.Equal(["0 sem pausa aberta"], await QueryAsync(SessionState));
    }

    [Fact]
    public async Task Depois_da_migracao_a_sessao_da_a1_troca_a_senha_e_encerra_a_outra()
    {
        // Arrange: a conta e as duas sessões são gravadas com o banco ainda no esquema da A1.
        const string password = "cavalo bateria grampo azul";
        const string newPassword = "tigela janela moeda verde";
        var now = Login + TimeSpan.FromDays(1);
        using var keys = new KeyFolder();
        await MigrateAsync("InitialCreate");
        await using var provider = BuildProvider(now, keys.SigningKeyPath);
        await using var scope = provider.CreateAsyncScope();
        Assert.True(EmailAddress.TryCreate("pessoa@example.com", out var email));
        var accounts = scope.ServiceProvider.GetRequiredService<IAccountService>();
        var account = await accounts.CreateAsync(email, password);
        var token = RefreshTokenSecret.Generate();
        await InsertSessionAsync(account!.Id, token.Hash);
        await InsertSessionAsync(account.Id, RefreshTokenSecret.Generate().Hash);
        await MigrateAsync();

        // Act
        var response = await scope.ServiceProvider.GetRequiredService<IChangePasswordUseCase>()
            .ExecuteAsync(new ChangePasswordRequest(password, newPassword), token.Value);

        // Assert
        Assert.Equal(200, response.StatusCode);
        var sessions = await NewContext().Sessions.Include(session => session.Tokens).ToListAsync(CancellationToken);
        var kept = Assert.Single(sessions, session => session.RevokedAt is null);
        Assert.Equal(2, kept.Tokens.Count);
        Assert.Equal(now, Assert.Single(sessions, session => session != kept).RevokedAt);
        Assert.Null(await accounts.AuthenticateAsync(email, password));
        Assert.NotNull(await accounts.AuthenticateAsync(email, newPassword));
    }

    // A composição do serviço, com a hora do teste.
    private ServiceProvider BuildProvider(DateTimeOffset now, string signingKeyPath)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(new TimeProviderStub(now));
        services.AddApplication(CommonPasswords.Load());
        services.AddInfrastructure(ConnectionString);
        services.AddAccessTokens(signingKeyPath, true, new AccessTokenOptions("rende-auth", "rende-api"));

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    // Sem o nome da migração, vai até a mais nova. Com um nome anterior à atual, desfaz as que vieram depois.
    private Task MigrateAsync(string? target = null) =>
        NewContext().GetService<IMigrator>().MigrateAsync(target, CancellationToken);

    private Task<List<string>> SessionColumnsAsync() =>
        QueryAsync("SELECT column_name::text FROM information_schema.columns WHERE table_name = 'SESSIONS'");

    private async Task<Guid> InsertUserAsync()
    {
        var id = Guid.NewGuid();

        await ExecuteAsync(
            """
            INSERT INTO "USERS" ("ID", "ACCESS_FAILED_COUNT", "EMAIL_CONFIRMED", "LOCKOUT_ENABLED",
                "PHONE_NUMBER_CONFIRMED", "TWO_FACTOR_ENABLED")
            VALUES (@id, 0, FALSE, TRUE, FALSE, FALSE)
            """,
            new NpgsqlParameter("id", id));

        return id;
    }

    private async Task InsertSessionAsync(Guid userId, byte[] tokenHash)
    {
        var sessionId = Guid.NewGuid();

        await ExecuteAsync(
            """
            INSERT INTO "SESSIONS" ("ID", "USER_ID", "STARTED_AT", "LAST_USED_AT") VALUES (@id, @user, @login, @login);
            INSERT INTO "REFRESH_TOKENS" ("ID", "SESSION_ID", "TOKEN_HASH") VALUES (@token, @id, @hash);
            """,
            new NpgsqlParameter("id", sessionId),
            new NpgsqlParameter("user", userId),
            new NpgsqlParameter("login", Login),
            new NpgsqlParameter("token", Guid.NewGuid()),
            new NpgsqlParameter("hash", tokenHash));
    }

    private sealed record Renewal(TokenExchange Exchange);

    // Apagada também quando o teste falha: guarda uma chave privada.
    private sealed class KeyFolder : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("rende-auth-migration-");

        public string SigningKeyPath => Path.Combine(_folder.FullName, "signing.pem");

        public void Dispose() => _folder.Delete(recursive: true);
    }

    private sealed class TimeProviderStub(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
