using Microsoft.EntityFrameworkCore;
using Npgsql;
using Rende.Auth.Infrastructure.Identity;
using Testcontainers.PostgreSql;

namespace Rende.Auth.Tests.Shared;

// Um contêiner PostgreSQL por coleção de testes. Cada teste recebe um banco próprio, copiado de um
// modelo que já tem as migrations aplicadas (as mesmas que o bundle aplica em produção).
// Este arquivo é compartilhado por arquivo ligado: cada assembly de teste o compila e sobe o seu contêiner.
public sealed class PostgreSqlFixture : IAsyncLifetime
{
    private const string TemplateDatabase = "template_rende_auth";

    // Criado no InitializeAsync: o Build() já consulta o Docker e lança DockerUnavailableException,
    // que, num inicializador de campo, sairia do construtor da fixture sem a mensagem em português.
    private PostgreSqlContainer? _container;

    private string _adminConnectionString = string.Empty;

    public async ValueTask InitializeAsync()
    {
        try
        {
            _container = new PostgreSqlBuilder("postgres:16").Build();
            await _container.StartAsync();
        }
        catch (Exception ex)
        {
            // Nada de Skip: um verde que não tocou o banco é pior que um vermelho.
            // Qualquer falha aqui vira a mesma orientação: o Docker parado lança DockerUnavailableException,
            // mas um DOCKER_HOST malformado sai como TypeInitializationException, em inglês e sem pista.
            throw CreateStartupFailure(ex);
        }

        // Conexão administrativa sempre ao banco "postgres": o modelo não pode ter conexão aberta
        // durante o CREATE DATABASE ... TEMPLATE.
        _adminConnectionString = BuildConnectionString("postgres");

        await ExecuteAdminAsync($"CREATE DATABASE \"{TemplateDatabase}\"");

        var options = new DbContextOptionsBuilder<AuthDbContext>()
            .UseNpgsql(BuildConnectionString(TemplateDatabase))
            .Options;

        await using (var context = new AuthDbContext(options))
        {
            await context.Database.MigrateAsync();
        }

        // Só aqui, no setup, nenhum teste está em andamento: limpar todos os pools durante os testes
        // derrubaria as conexões dos testes vizinhos.
        NpgsqlConnection.ClearAllPools();
    }

    public static InvalidOperationException CreateStartupFailure(Exception cause) =>
        new(
            "Os testes de integração precisam do Docker em execução. Inicie o Docker (e confira a variável "
            + "DOCKER_HOST, se você a definiu) e rode os testes de novo.",
            cause);

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    // Síncrono de propósito, para poder ser chamado no construtor da classe de teste.
    public string CreateDatabase()
    {
        var name = $"test_{Guid.NewGuid():N}";

        ExecuteAdmin($"CREATE DATABASE \"{name}\" TEMPLATE \"{TemplateDatabase}\"");

        return BuildConnectionString(name);
    }

    public void DropDatabase(string connectionString)
    {
        var name = new NpgsqlConnectionStringBuilder(connectionString).Database!;

        // Limpa o pool desta connection string e derruba o banco. O serviço acrescenta opções a ela e por isso tem
        // outro pool: as conexões dele, e as que mais sobrarem, o FORCE encerra.
        using var connection = new NpgsqlConnection(connectionString);
        NpgsqlConnection.ClearPool(connection);
        ExecuteAdmin($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
    }

    // Encerra no servidor as conexões deste banco, ociosas ou em uso: é o mesmo 57P01 que um reinício deixa no pool.
    // Devolve quantas eram, e só volta com todas encerradas.
    public static int DropConnections(string connectionString)
    {
        var separate = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };

        using var connection = new NpgsqlConnection(separate.ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(
            "SELECT count(*) FILTER (WHERE pg_terminate_backend(pid, 30000)) FROM pg_stat_activity "
            + "WHERE datname = current_database() AND backend_type = 'client backend' AND pid <> pg_backend_pid()",
            connection);

        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private string BuildConnectionString(string database)
    {
        var builder = new NpgsqlConnectionStringBuilder(_container!.GetConnectionString())
        {
            Database = database,
        };

        return builder.ConnectionString;
    }

    private void ExecuteAdmin(string sql)
    {
        using var connection = new NpgsqlConnection(_adminConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        command.ExecuteNonQuery();
    }

    private async Task ExecuteAdminAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_adminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
