using Microsoft.EntityFrameworkCore;
using Npgsql;
using Rende.Auth.Infrastructure.Identity;

namespace Rende.Auth.Infrastructure.Tests.Identity;

// Variável de ambiente e diretório atual são estado global do processo: a classe fica
// numa coleção que não roda em paralelo com as demais e restaura os dois no Dispose.
[CollectionDefinition(nameof(AuthDbContextFactoryTests), DisableParallelization = true)]
public class AuthDbContextFactoryCollection;

[Collection(nameof(AuthDbContextFactoryTests))]
public sealed class AuthDbContextFactoryTests : IDisposable
{
    private const string VariableName = "ConnectionStrings__DefaultConnection";

    private readonly string? _originalVariable = Environment.GetEnvironmentVariable(VariableName);
    private readonly string _originalDirectory = Directory.GetCurrentDirectory();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rende-auth-factory-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(VariableName, _originalVariable);
        Directory.SetCurrentDirectory(_originalDirectory);

        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Usa_a_connection_string_da_variavel_de_ambiente_sem_ler_arquivo()
    {
        // Arrange
        const string connection = "Host=banco-do-ambiente;Database=ambiente;Username=u;Password=p";
        Environment.SetEnvironmentVariable(VariableName, connection);
        EnterDirectoryWithoutSettingsFile();
        var factory = new AuthDbContextFactory();

        // Act
        using var context = factory.CreateDbContext([]);

        // Assert
        Assert.Equal(connection, context.Database.GetConnectionString());
    }

    [Fact]
    public void A_variavel_de_ambiente_vale_mais_que_o_arquivo()
    {
        // Arrange
        const string connection = "Host=banco-do-ambiente;Database=ambiente;Username=u;Password=p";
        Environment.SetEnvironmentVariable(VariableName, connection);
        EnterDirectoryWithSettingsFile("Host=banco-do-arquivo;Database=arquivo;Username=u;Password=p");
        var factory = new AuthDbContextFactory();

        // Act
        using var context = factory.CreateDbContext([]);

        // Assert
        Assert.Equal(connection, context.Database.GetConnectionString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Sem_a_variavel_de_ambiente_le_o_appsettings_de_desenvolvimento(string? value)
    {
        // Arrange
        const string connection = "Host=banco-do-arquivo;Database=arquivo;Username=u;Password=p";
        Environment.SetEnvironmentVariable(VariableName, value);
        EnterDirectoryWithSettingsFile(connection);
        var factory = new AuthDbContextFactory();

        // Act
        using var context = factory.CreateDbContext([]);

        // Assert
        Assert.Equal(connection, context.Database.GetConnectionString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Sem_variavel_e_sem_arquivo_o_erro_cita_as_duas_fontes(string? value)
    {
        // Arrange
        Environment.SetEnvironmentVariable(VariableName, value);
        EnterDirectoryWithoutSettingsFile();
        var factory = new AuthDbContextFactory();

        // Act
        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateDbContext([]));

        // Assert
        Assert.Contains(VariableName, exception.Message);
        Assert.Contains("appsettings.Development.json", exception.Message);
    }

    [Fact]
    public void O_appsettings_de_desenvolvimento_do_repositorio_aponta_para_o_banco_local_na_porta_5433()
    {
        // Arrange
        Environment.SetEnvironmentVariable(VariableName, null);
        Directory.SetCurrentDirectory(Path.Combine(RepositoryRoot(), "src", "Rende.Auth.Infrastructure"));
        var factory = new AuthDbContextFactory();

        // Act
        using var context = factory.CreateDbContext([]);

        // Assert
        var connection = new NpgsqlConnectionStringBuilder(context.Database.GetConnectionString());
        Assert.Equal("localhost", connection.Host);
        Assert.Equal(5433, connection.Port);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Rende.Auth.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Raiz do repositório não encontrada.");
    }

    // Simula rodar o dotnet ef a partir de src/Rende.Auth.Infrastructure, sem o irmão Api.
    private void EnterDirectoryWithoutSettingsFile()
    {
        var infrastructure = Path.Combine(_root, "Rende.Auth.Infrastructure");
        Directory.CreateDirectory(infrastructure);
        Directory.SetCurrentDirectory(infrastructure);
    }

    private void EnterDirectoryWithSettingsFile(string connectionString)
    {
        var infrastructure = Path.Combine(_root, "Rende.Auth.Infrastructure");
        var api = Path.Combine(_root, "Rende.Auth.Api");
        Directory.CreateDirectory(infrastructure);
        Directory.CreateDirectory(api);
        File.WriteAllText(
            Path.Combine(api, "appsettings.Development.json"),
            $$"""{ "ConnectionStrings": { "DefaultConnection": "{{connectionString}}" } }""");
        Directory.SetCurrentDirectory(infrastructure);
    }
}
