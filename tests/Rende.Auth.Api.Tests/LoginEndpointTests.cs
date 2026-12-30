using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Rende.Auth.Infrastructure.Identity;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-04 e RN-05 por HTTP.
public sealed class LoginEndpointTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    [Fact]
    public async Task Login_certo_responde_200_com_a_conta_e_o_cookie()
    {
        // Arrange
        var id = await CreateAccountAsync();

        // Act
        var response = await LoginAsync("PESSOA@example.com");

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
        Assert.Single(SetCookies(response));
        var user = (await ReadJsonAsync(response)).GetProperty("data").GetProperty("user");
        Assert.Equal((id, Email), (user.GetProperty("id").GetGuid(), user.GetProperty("email").GetString()));
    }

    // Gerado só no primeiro login de conta inexistente, o hash falso faria aquele pedido custar mais que os outros. Sem
    // usuário de demonstração, nada mais na partida chama o HashPassword.
    [Fact]
    public void O_hash_falso_ja_existe_quando_a_partida_termina_antes_de_qualquer_pedido()
    {
        // Arrange
        var calls = new HasherCalls();
        ConfigureServices = services => PasswordHasherStub.Register(services, calls);

        // Act
        _ = Factory.Services;

        // Assert
        Assert.Equal(1, calls.Hashed);
    }

    [Fact]
    public async Task Conta_inexistente_senha_errada_conta_sem_senha_e_bloqueada_recebem_a_mesma_resposta()
    {
        // Arrange
        await CreateAccountAsync();
        await CreateAccountWithoutPasswordAsync("externa@example.com");
        var lockedId = await CreateAccountAsync("bloqueada@example.com");
        var lockoutEnd = Now + TimeSpan.FromMinutes(5);
        await UseDatabaseAsync(context => context.Users.Where(user => user.Id == lockedId)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.LockoutEnd, lockoutEnd), CancellationToken));

        // Act
        var responses = new[]
        {
            await SnapshotAsync(await LoginAsync("ninguem@example.com")),
            await SnapshotAsync(await LoginAsync(Email, WrongPassword)),
            await SnapshotAsync(await LoginAsync("externa@example.com")),
            await SnapshotAsync(await LoginAsync("bloqueada@example.com", WrongPassword)),
            await SnapshotAsync(await LoginAsync("bloqueada@example.com")),
        };

        // Assert
        await AssertRefusalAsync(await LoginAsync("ninguem@example.com"), 401, RefusedMessage);
        Assert.All(responses, response => Assert.Equal(responses[0].Status, response.Status));
        Assert.All(responses, response => Assert.Equal(responses[0].Headers, response.Headers));
        Assert.All(responses, response => Assert.Equal(responses[0].Body, response.Body));
        Assert.DoesNotContain(responses[0].Headers, header => header.StartsWith("Set-Cookie", StringComparison.Ordinal));
        Assert.Contains("Cache-Control: no-store", responses[0].Headers);
    }

    [Theory]
    [InlineData(14)]
    [InlineData(129)]
    public async Task Senha_fora_do_tamanho_da_RN02_responde_401_no_login(int length)
    {
        // Arrange
        await CreateAccountAsync();

        // Act
        var response = await LoginAsync(password: new string('a', length));

        // Assert
        await AssertRefusalAsync(response, 401, RefusedMessage);
        Assert.Empty(SetCookies(response));
    }

    [Theory]
    [InlineData(null, Password, "Informe o e-mail.", "email")]
    [InlineData("sem-arroba", Password, "Confira o e-mail: ele precisa ser parecido com nome@exemplo.com.", "email")]
    [InlineData(Email, null, "Informe a senha.", "password")]
    public async Task Email_ou_senha_nao_informados_respondem_400_com_o_campo(
        string? email, string? password, string message, string field)
    {
        // Arrange
        await CreateAccountAsync();

        // Act
        var response = await LoginAsync(email, password);

        // Assert
        await AssertRefusalAsync(response, 400, message, field);
        Assert.Empty(SetCookies(response));
    }

    [Fact]
    public async Task Bloqueio_pelo_quinto_erro_nao_encerra_a_sessao_aberta()
    {
        // Arrange
        var token = await OpenSessionAsync();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.Equal(401, (int)(await LoginAsync(password: WrongPassword)).StatusCode);
        }

        // Act
        var blocked = await LoginAsync();
        var renewed = await RefreshAsync(token);

        // Assert
        Assert.Equal(401, (int)blocked.StatusCode);
        Assert.Equal(200, (int)renewed.StatusCode);
    }

    // RN-23: a senha muda enquanto o hash deste login é conferido. Por fora, é a mesma recusa da RN-04.
    [Fact]
    public async Task Senha_mudada_no_meio_do_login_recebe_a_recusa_comum_e_a_sessao_do_cookie_continua()
    {
        // Arrange
        var calls = new HasherCalls();
        ConfigureServices = services => PasswordHasherStub.Register(services, calls);
        var token = await OpenSessionAsync();
        var ordinary = await SnapshotAsync(await LoginAsync(password: WrongPassword));
        calls.DuringVerification = ChangeCredentialFromOutside;

        // Act
        var response = await SnapshotAsync(await LoginAsync(token: token));

        // Assert
        Assert.Equal(401, response.Status);
        Assert.Equal(ordinary.Headers, response.Headers);
        Assert.Equal(ordinary.Body, response.Body);
        Assert.Null(Assert.Single(await ReadSessionsAsync()).RevokedAt);
        Assert.DoesNotContain(Logs.Entries, entry => entry.Message.Contains("Login certo"));
        Assert.Equal(200, (int)(await RefreshAsync(token)).StatusCode);
    }

    // Por outra conexão, de dentro do dublê do hasher.
    private void ChangeCredentialFromOutside()
    {
        using var connection = new NpgsqlConnection(ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(
            """UPDATE "USERS" SET "PASSWORD_HASH" = 'hash-de-outra-senha', "SECURITY_STAMP" = 'carimbo-novo'""",
            connection);
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    private async Task CreateAccountWithoutPasswordAsync(string email)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<UserManager<AuthUser>>()
            .CreateAsync(new AuthUser { UserName = email, Email = email });
        Assert.True(result.Succeeded);
    }

    // A resposta inteira, menos o que varia com a hora.
    private static async Task<(int Status, string[] Headers, byte[] Body)> SnapshotAsync(HttpResponseMessage response)
    {
        var headers = response.Headers.Concat(response.Content.Headers)
            .Where(header => header.Key != "Date")
            .Select(header => $"{header.Key}: {string.Join(",", header.Value)}")
            .Order(StringComparer.Ordinal)
            .ToArray();

        return ((int)response.StatusCode, headers, await response.Content.ReadAsByteArrayAsync(CancellationToken));
    }
}
