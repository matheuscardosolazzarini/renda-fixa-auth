using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-16, com o serviço em memória: a partida dele é a mesma do processo de verdade.
public sealed class DemoUserTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    private const string DemoEmail = "demo@example.com";
    private const string DemoPassword = "rende-demonstracao";

    [Fact]
    public async Task Com_as_duas_chaves_a_conta_nasce_na_partida_com_o_cadastro_fechado()
    {
        // Arrange
        Settings.Remove(RegistrationKey);
        ConfigureDemoUser();

        // Act
        _ = Client;
        var accounts = await CountAccountsAsync();
        var sessions = await ReadSessionsAsync();
        var login = await LoginAsync(DemoEmail, DemoPassword);

        // Assert
        Assert.Equal(1, accounts);
        Assert.Empty(sessions);
        Assert.Equal(200, (int)login.StatusCode);
    }

    [Fact]
    public async Task Duas_partidas_criam_uma_conta_so_e_o_aviso_sai_em_cada_uma()
    {
        // Arrange
        ConfigureDemoUser();

        // Act
        _ = Client;
        using var restarted = NewFactory().CreateClient();

        // Assert
        Assert.Equal(1, await CountAccountsAsync());
        Assert.Equal(2, Logs.Entries.Count(entry =>
            entry.Level == LogLevel.Warning && entry.Message.StartsWith("Usuário de demonstração configurado")));
        Assert.DoesNotContain(Logs.Entries, entry => entry.Everything.Contains(DemoPassword));
        Assert.DoesNotContain(Logs.Entries, entry =>
            entry.Everything.Contains(DemoEmail, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Conta_que_ja_existe_com_o_email_nao_muda_nem_a_senha()
    {
        // Arrange
        await CreateAccountAsync(DemoEmail, Password);
        var before = await ReadHashAsync();
        ConfigureDemoUser();

        // Act
        using var restarted = NewFactory().CreateClient();
        var oldPassword = await restarted.PostAsync(
            "/api/auth/login", JsonContent.Create(new { email = DemoEmail, password = Password }), CancellationToken);
        var demoPassword = await restarted.PostAsync(
            "/api/auth/login", JsonContent.Create(new { email = DemoEmail, password = DemoPassword }),
            CancellationToken);

        // Assert
        Assert.Equal(200, (int)oldPassword.StatusCode);
        Assert.Equal(401, (int)demoPassword.StatusCode);
        Assert.Equal(before, await ReadHashAsync());
        Assert.Equal(1, await CountAccountsAsync());
    }

    [Fact]
    public async Task Sem_as_chaves_nenhuma_conta_e_criada()
    {
        // Arrange
        var client = Client;

        // Act
        var accounts = await CountAccountsAsync();

        // Assert
        Assert.NotNull(client);
        Assert.Equal(0, accounts);
        Assert.DoesNotContain(Logs.Entries, entry => entry.Message.StartsWith("Usuário de demonstração"));
    }

    private void ConfigureDemoUser()
    {
        Settings["DemoUser:Email"] = DemoEmail;
        Settings["DemoUser:Password"] = DemoPassword;
    }

    private Task<string?> ReadHashAsync() =>
        UseDatabaseAsync(context => context.Users.Select(user => user.PasswordHash).SingleAsync(CancellationToken));
}
