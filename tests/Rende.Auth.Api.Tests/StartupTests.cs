using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Rende.Auth.Application.Passwords;
using Rende.Auth.Infrastructure.Identity;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// O que a partida faz, num processo de verdade: a ordem entre checar e agir, a chave, o usuário de demonstração e a
// lista de senhas comuns.
public sealed class StartupTests(PostgreSqlFixture postgres) : IDisposable
{
    private const string DemoEmail = "demo.zq9@example.com";
    private const string DemoPassword = "zq9 senha de demonstracao";
    private const string DemoWarning = "Usuário de demonstração configurado";
    private const string Listening = "Now listening on";
    private const string DatabaseFailure =
        "Não foi possível criar o usuário de demonstração: o banco não respondeu ou recusou o pedido. Confira "
        + "ConnectionStrings:DefaultConnection, se o banco está no ar e se a migração foi aplicada.";

    private readonly string _folder = Directory.CreateTempSubdirectory("rende-auth-partida-").FullName;
    private readonly List<string> _databases = [];

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    private string KeyPath => Path.Combine(_folder, "signing.pem");

    public void Dispose()
    {
        foreach (var database in _databases)
        {
            postgres.DropDatabase(database);
        }

        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task Com_a_geracao_ligada_a_chave_nasce_na_partida_e_a_seguinte_usa_a_mesma()
    {
        // Arrange
        var settings = Settings();
        settings["SigningKey:GenerateIfMissing"] = "true";

        // Act
        var first = await StartAndReadKeyIdAsync(settings);
        var second = await StartAndReadKeyIdAsync(settings);

        // Assert: o aviso sai antes de o serviço escutar, sem nenhum pedido.
        Assert.Equal(first.KeyId, second.KeyId);
        Assert.Equal(first.File, second.File);
        foreach (var output in new[] { first.Output, second.Output })
        {
            Assert.InRange(
                output.IndexOf("A geração automática da chave de assinatura está ligada", StringComparison.Ordinal),
                0, output.IndexOf(Listening, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Sem_a_chave_de_assinatura_o_servico_nao_sobe()
    {
        // Arrange
        var settings = Settings();

        // Act
        await using var service = await ServiceProcess.StartAsync(settings);

        // Assert
        Assert.Equal(1, service.ExitCode);
        Assert.StartsWith("SigningKey:Path ", service.Error);
        Assert.False(File.Exists(KeyPath));
    }

    // O usuário de demonstração está certo e o banco também: o erro em outra chave vem antes de qualquer efeito.
    [Theory]
    [InlineData("RateLimiting:RequestsPerMinute", "0")]
    [InlineData("AllowedHosts", ";")]
    [InlineData("Registration:Enabled", "sim")]
    [InlineData("ForwardedHeaders:KnownNetworks:0", "rede")]
    [InlineData("Jwt:Audience", "")]
    [InlineData("SigningKey:GenerateIfMissing", "false")]
    public async Task Com_erro_em_outra_chave_nenhuma_conta_e_criada(string key, string value)
    {
        // Arrange
        var database = NewDatabase();
        var settings = DemoSettings(database);
        settings["SigningKey:GenerateIfMissing"] = "true";
        settings[key] = value;

        // Act
        await using var service = await ServiceProcess.StartAsync(settings);

        // Assert
        Assert.Equal(1, service.ExitCode);
        Assert.Equal(0, await CountAccountsAsync(database));
        Assert.False(File.Exists(KeyPath));
    }

    [Theory]
    [InlineData("porta fechada")]
    [InlineData("senha do banco errada")]
    [InlineData("banco que nao existe")]
    [InlineData("banco sem a migracao")]
    public async Task Banco_que_falha_na_criacao_do_usuario_de_demonstracao_sai_com_codigo_1(string failure)
    {
        // Arrange
        var connectionString = BrokenConnectionString(failure);
        var settings = DemoSettings(connectionString);
        settings["SigningKey:GenerateIfMissing"] = "true";
        settings["Logging:LogLevel:Default"] = "Trace";
        settings["Logging:LogLevel:Microsoft.AspNetCore"] = "Trace";

        // Act
        await using var service = await ServiceProcess.StartAsync(settings);

        // Assert: a saída de erro é só a mensagem, e o log não tem a connection string nem as senhas.
        Assert.Equal(1, service.ExitCode);
        Assert.Equal(DatabaseFailure, service.Error.TrimEnd());
        Assert.DoesNotContain(connectionString, service.Everything);
        Assert.DoesNotContain("zq9senha-do-banco", service.Everything);
        Assert.DoesNotContain(DemoPassword, service.Everything);
        Assert.DoesNotContain(DemoEmail, service.Everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Listening, service.Output);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public async Task O_usuario_de_demonstracao_e_criado_antes_de_o_servico_escutar(string environment)
    {
        // Arrange
        var database = NewDatabase();
        var settings = DemoSettings(database);
        settings["SigningKey:GenerateIfMissing"] = "true";
        settings["Logging:LogLevel:Default"] = "Trace";
        settings["Logging:LogLevel:Microsoft.AspNetCore"] = "Trace";

        // Act
        await using var service = await ServiceProcess.StartAsync(settings, environment);
        Assert.Null(service.ExitCode);
        using var client = new HttpClient();
        var health = await client.GetStringAsync($"http://127.0.0.1:{service.Port}/health", CancellationToken);
        var accounts = await CountAccountsAsync(database);

        // Assert
        Assert.Equal("Healthy", health);
        Assert.Equal(1, accounts);
        var output = service.Output;
        Assert.InRange(
            output.IndexOf(DemoWarning, StringComparison.Ordinal),
            0, output.IndexOf(Listening, StringComparison.Ordinal));
        Assert.DoesNotContain(database, service.Everything);
        Assert.DoesNotContain(DemoPassword, service.Everything);
        Assert.DoesNotContain(DemoEmail, service.Everything, StringComparison.OrdinalIgnoreCase);
    }

    // Em processo novo: o EF avisa só quando monta o modelo, uma vez por processo. O usuário de demonstração o faz
    // montar na partida, e o aviso dele prova que os avisos aparecem na saída.
    [Fact]
    public async Task A_partida_nao_avisa_sobre_os_tipos_retirados_do_modelo()
    {
        // Arrange
        var settings = DemoSettings(NewDatabase());
        settings["SigningKey:GenerateIfMissing"] = "true";

        // Act
        await using var service = await ServiceProcess.StartAsync(settings);

        // Assert
        Assert.Null(service.ExitCode);
        Assert.Contains(DemoWarning, service.Output);
        Assert.DoesNotContain("mapped explicitly and then ignored", service.Everything);
    }

    // A lista é um recurso do assembly: o teste roda o serviço numa cópia, com os bytes dele alterados.
    [Theory]
    [InlineData("ausente")]
    [InlineData("so com linhas de comentario")]
    public async Task Sem_a_lista_de_senhas_comuns_o_servico_sai_com_codigo_1(string problem)
    {
        // Arrange
        var apiCopy = CopyApi();
        BreakPasswordList(Path.Combine(apiCopy, "Rende.Auth.Application.dll"), problem);
        var settings = Settings();
        settings["SigningKey:GenerateIfMissing"] = "true";

        // Act
        await using var service = await ServiceProcess.StartAsync(settings, apiDirectory: apiCopy);

        // Assert
        Assert.Equal(1, service.ExitCode);
        Assert.Equal(
            "A lista de senhas comuns embutida no serviço está ausente ou vazia. Reinstale o serviço com uma imagem "
            + "íntegra.",
            service.Error.TrimEnd());
        Assert.False(File.Exists(KeyPath));
    }

    private static async Task<int> CountAccountsAsync(string connectionString)
    {
        await using var context = new AuthDbContext(
            new DbContextOptionsBuilder<AuthDbContext>().UseNpgsql(connectionString).Options);

        return await context.Users.CountAsync(CancellationToken);
    }

    private static void BreakPasswordList(string assemblyPath, string problem)
    {
        const string resource = "Rende.Auth.Application.Passwords.common-passwords.txt";
        var bytes = File.ReadAllBytes(assemblyPath);

        if (problem == "ausente")
        {
            // O nome do recurso nos metadados está em UTF-8; o texto que o código procura, em UTF-16.
            bytes[IndexOf(bytes, Encoding.UTF8.GetBytes(resource)) + resource.Length - 1] = (byte)'x';
        }
        else
        {
            using var stream = typeof(CommonPasswords).Assembly.GetManifestResourceStream(resource)!;
            using var content = new MemoryStream();
            stream.CopyTo(content);
            var list = content.ToArray();
            var start = IndexOf(bytes, list);

            // O primeiro caractere de cada linha vira #, e a leitura passa a ignorar todas.
            for (var index = 0; index < list.Length; index++)
            {
                if (index == 0 || list[index - 1] == '\n')
                {
                    bytes[start + index] = (byte)'#';
                }
            }
        }

        File.WriteAllBytes(assemblyPath, bytes);
    }

    private static int IndexOf(byte[] content, byte[] value)
    {
        var index = content.AsSpan().IndexOf(value);
        Assert.True(index >= 0);

        return index;
    }

    private string CopyApi()
    {
        var copy = Directory.CreateDirectory(Path.Combine(_folder, "api")).FullName;
        foreach (var file in Directory.EnumerateFiles(ServiceProcess.ApiDirectory))
        {
            File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
        }

        return copy;
    }

    private Dictionary<string, string> Settings(string? connectionString = null) => new()
    {
        ["ConnectionStrings:DefaultConnection"] =
            connectionString ?? "Host=127.0.0.1;Port=1;Database=nenhum;Username=nenhum;Password=nenhum;Timeout=1",
        ["SigningKey:Path"] = KeyPath,
    };

    private Dictionary<string, string> DemoSettings(string connectionString)
    {
        var settings = Settings(connectionString);
        settings["DemoUser:Email"] = DemoEmail;
        settings["DemoUser:Password"] = DemoPassword;

        return settings;
    }

    private string NewDatabase()
    {
        var connectionString = postgres.CreateDatabase();
        _databases.Add(connectionString);

        return connectionString;
    }

    private string BrokenConnectionString(string failure)
    {
        if (failure == "porta fechada")
        {
            return "Host=127.0.0.1;Port=1;Database=nenhum;Username=nenhum;Password=zq9senha-do-banco;Timeout=1";
        }

        var database = NewDatabase();

        return failure switch
        {
            "senha do banco errada" => Replace(database, "Password", "zq9senha-do-banco"),
            "banco que nao existe" => Replace(database, "Database", "nao_existe"),
            // O banco "postgres" do contêiner não tem as tabelas.
            _ => Replace(database, "Database", "postgres"),
        };
    }

    private static string Replace(string connectionString, string key, string value)
    {
        var builder = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connectionString };
        builder[key] = value;

        return builder.ConnectionString;
    }

    private async Task<(string KeyId, string File, string Output)> StartAndReadKeyIdAsync(
        Dictionary<string, string> settings)
    {
        await using var service = await ServiceProcess.StartAsync(settings);
        Assert.Null(service.ExitCode);
        using var client = new HttpClient();
        using var keys = JsonDocument.Parse(await client.GetStringAsync(
            $"http://127.0.0.1:{service.Port}/.well-known/jwks.json", CancellationToken));

        return (
            keys.RootElement.GetProperty("keys")[0].GetProperty("kid").GetString()!,
            Convert.ToHexString(SHA256.HashData(await System.IO.File.ReadAllBytesAsync(KeyPath, CancellationToken))),
            service.Output);
    }
}
