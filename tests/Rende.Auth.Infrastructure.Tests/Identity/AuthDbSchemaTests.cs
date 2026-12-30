using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Rende.Auth.Domain.Entities;
using Rende.Auth.Infrastructure.Identity;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Infrastructure.Tests.Identity;

[Collection("PostgreSQL")]
public sealed class AuthDbSchemaTests(PostgreSqlFixture fixture) : DatabaseTestBase(fixture)
{
    private const string MigrationsHistory = "__EFMigrationsHistory";

    private const string UserTables = "table_schema NOT IN ('pg_catalog', 'information_schema')";

    [Fact]
    public async Task O_banco_tem_so_as_quatro_tabelas_e_o_historico_de_migracoes()
    {
        // Arrange
        string[] expected = ["REFRESH_TOKENS", "SESSIONS", "USERS", "USER_LOGINS", MigrationsHistory];

        // Act
        var tables = await QueryAsync($"SELECT table_name FROM information_schema.tables WHERE {UserTables}");

        // Assert
        Assert.Equal(Sorted(expected), Sorted(tables));
    }

    [Fact]
    public async Task Cada_tabela_tem_exatamente_as_colunas_esperadas()
    {
        // Arrange
        string[] expected =
        [
            "REFRESH_TOKENS.EXCHANGED_AT timestamp with time zone null",
            "REFRESH_TOKENS.ID uuid not null",
            "REFRESH_TOKENS.SESSION_ID uuid not null",
            "REFRESH_TOKENS.TOKEN_HASH bytea not null",
            "SESSIONS.ID uuid not null",
            "SESSIONS.LAST_USED_AT timestamp with time zone not null",
            "SESSIONS.PASSWORD_FAILED_COUNT integer not null",
            "SESSIONS.PASSWORD_PAUSED_UNTIL timestamp with time zone null",
            "SESSIONS.REVOKED_AT timestamp with time zone null",
            "SESSIONS.STARTED_AT timestamp with time zone not null",
            "SESSIONS.USER_ID uuid not null",
            "USERS.ACCESS_FAILED_COUNT integer not null",
            "USERS.CONCURRENCY_STAMP text null",
            "USERS.EMAIL character varying null",
            "USERS.EMAIL_CONFIRMED boolean not null",
            "USERS.ID uuid not null",
            "USERS.LOCKOUT_ENABLED boolean not null",
            "USERS.LOCKOUT_END timestamp with time zone null",
            "USERS.NORMALIZED_EMAIL character varying null",
            "USERS.NORMALIZED_USER_NAME character varying null",
            "USERS.PASSWORD_HASH text null",
            "USERS.PHONE_NUMBER text null",
            "USERS.PHONE_NUMBER_CONFIRMED boolean not null",
            "USERS.SECURITY_STAMP text null",
            "USERS.TWO_FACTOR_ENABLED boolean not null",
            "USERS.USER_NAME character varying null",
            "USER_LOGINS.LOGIN_PROVIDER text not null",
            "USER_LOGINS.PROVIDER_DISPLAY_NAME text null",
            "USER_LOGINS.PROVIDER_KEY text not null",
            "USER_LOGINS.USER_ID uuid not null"
        ];

        // Act
        var columns = await QueryAsync(
            "SELECT table_name || '.' || column_name || ' ' || data_type || "
            + "CASE is_nullable WHEN 'YES' THEN ' null' ELSE ' not null' END "
            + $"FROM information_schema.columns WHERE {UserTables} AND table_name <> '{MigrationsHistory}'");

        // Assert
        Assert.Equal(Sorted(expected), Sorted(columns));
    }

    [Fact]
    public async Task Tabelas_e_colunas_usam_snake_case_maiusculo()
    {
        // Arrange
        const string upperSnakeCase = "^[A-Z]+(_[A-Z]+)*$";

        // Act
        var names = await QueryAsync(
            $"SELECT table_name FROM information_schema.columns WHERE {UserTables} AND table_name <> '{MigrationsHistory}' "
            + $"UNION SELECT column_name FROM information_schema.columns WHERE {UserTables} AND table_name <> '{MigrationsHistory}'");

        // Assert
        Assert.NotEmpty(names);
        Assert.All(names, name => Assert.Matches(upperSnakeCase, name));
    }

    [Fact]
    public async Task Chaves_e_indices_tem_os_nomes_no_padrao_da_api()
    {
        // Arrange
        string[] expected =
        [
            "FK_REFRESH_TOKENS_SESSIONS_SESSION_ID",
            "FK_SESSIONS_USERS_USER_ID",
            "FK_USER_LOGINS_USERS_USER_ID",
            "IX_REFRESH_TOKENS_SESSION_ID",
            "IX_REFRESH_TOKENS_TOKEN_HASH",
            "IX_SESSIONS_USER_ID",
            "IX_USERS_NORMALIZED_EMAIL",
            "IX_USERS_NORMALIZED_USER_NAME",
            "IX_USER_LOGINS_USER_ID",
            "PK_REFRESH_TOKENS",
            "PK_SESSIONS",
            "PK_USERS",
            "PK_USER_LOGINS"
        ];

        // Act
        var names = await QueryAsync(
            $"SELECT indexname::text FROM pg_indexes WHERE schemaname = 'public' AND tablename <> '{MigrationsHistory}' "
            + "UNION SELECT conname::text FROM pg_constraint WHERE contype = 'f'");

        // Assert
        Assert.Equal(Sorted(expected), Sorted(names));
    }

    [Fact]
    public void O_modelo_nao_tem_mudanca_pendente_em_relacao_a_migracao()
    {
        // Arrange
        var context = NewContext();

        // Act
        var pending = context.Database.HasPendingModelChanges();

        // Assert
        Assert.False(pending);
    }

    // Sem comportamento que o exercite hoje na Session: a sessão nova entra sempre por Add.
    [Theory]
    [InlineData(typeof(Session))]
    [InlineData(typeof(RefreshToken))]
    public void O_id_da_sessao_e_do_token_nasce_no_dominio_e_nunca_e_gerado_pelo_ef(Type entity)
    {
        // Arrange
        var context = NewContext();

        // Act
        var id = context.Model.FindEntityType(entity)!.FindProperty(nameof(Session.Id))!;

        // Assert
        Assert.Equal(ValueGenerated.Never, id.ValueGenerated);
    }

    [Fact]
    public void A_versao_de_esquema_das_opcoes_do_identity_nao_acrescenta_tabela_ao_modelo()
    {
        // Arrange
        var services = new ServiceCollection();
        services.Configure<IdentityOptions>(options => options.Stores.SchemaVersion = IdentitySchemaVersions.Version3);
        using var provider = services.BuildServiceProvider();
        var options = new DbContextOptionsBuilder<AuthDbContext>()
            .UseNpgsql(NewContext().Database.GetConnectionString())
            .UseApplicationServiceProvider(provider)
            // Sem o cache, o modelo é montado de novo com estas opções, e não reaproveitado de outro teste.
            .EnableServiceProviderCaching(false)
            .Options;
        using var context = new AuthDbContext(options);

        // Act
        var tables = context.Model.GetEntityTypes().Select(entity => entity.GetTableName()!);

        // Assert
        Assert.Equal(Sorted(["REFRESH_TOKENS", "SESSIONS", "USERS", "USER_LOGINS"]), Sorted(tables));
    }

    private static IEnumerable<string> Sorted(IEnumerable<string> values) => values.Order(StringComparer.Ordinal);
}
