using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Rende.Auth.Infrastructure.Identity;

// O dotnet ef prioriza esta fábrica quando ela existe e não executa o Program.cs: gerar a migração e o bundle não
// depende da configuração do serviço.
//
// A connection string vem de duas fontes, nesta ordem: a variável de ambiente
// ConnectionStrings__DefaultConnection (é o que permite gerar e rodar o migration bundle onde não há
// appsettings.Development.json) e, na falta dela, o appsettings.Development.json da Api (o dotnet ef local). A leitura
// do JSON usa System.Text.Json para não exigir o pacote Microsoft.Extensions.Configuration.Json.
public class AuthDbContextFactory : IDesignTimeDbContextFactory<AuthDbContext>
{
    private const string EnvironmentVariableName = "ConnectionStrings__DefaultConnection";
    private const string SettingsFileName = "appsettings.Development.json";

    public AuthDbContext CreateDbContext(string[] args)
    {
        var optionsBuilder = new DbContextOptionsBuilder<AuthDbContext>();
        optionsBuilder.UseNpgsql(ReadConnectionString());

        return new AuthDbContext(optionsBuilder.Options);
    }

    private static string ReadConnectionString()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return fromEnvironment;
        }

        var apiSettingsPath = Path.Combine(Directory.GetCurrentDirectory(), "..", "Rende.Auth.Api", SettingsFileName);

        if (!File.Exists(apiSettingsPath))
        {
            throw new InvalidOperationException(
                $"Connection string não encontrada. Defina a variável de ambiente " +
                $"{EnvironmentVariableName} ou crie o arquivo {SettingsFileName} em " +
                $"{Path.GetFullPath(apiSettingsPath)}.");
        }

        // O arquivo tem comentário, que o leitor de configuração do .NET aceita e o padrão do JsonDocument recusa.
        using var stream = File.OpenRead(apiSettingsPath);
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });

        return document.RootElement
            .GetProperty("ConnectionStrings")
            .GetProperty("DefaultConnection")
            .GetString()!;
    }
}
