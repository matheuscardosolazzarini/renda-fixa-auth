using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-20: os eventos da troca de senha e da saída de todos.
public sealed class AccountEventLogTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    [Fact]
    public async Task A_troca_registra_as_outras_sessoes_encerradas_sem_contar_as_que_ja_nao_valiam()
    {
        // Arrange: uma vence antes da troca, outra já saiu e uma continua de pé.
        await OpenSessionAsync();
        Now = Start + TimeSpan.FromDays(8);
        var token = TokenFrom(await LoginAsync());
        await LogoutAsync(TokenFrom(await LoginAsync()));
        await LoginAsync();
        var id = (await ReadSessionsAsync())[0].UserId;

        // Act
        var response = await ChangePasswordAsync(token);

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
        AssertEvent(LogLevel.Information, $"Senha trocada na conta {id}. Outras sessões encerradas: 1.");
    }

    [Fact]
    public async Task A_saida_de_todos_registra_as_sessoes_encerradas_com_a_deste_aparelho()
    {
        // Arrange
        await OpenSessionAsync();
        Now = Start + TimeSpan.FromDays(8);
        var token = TokenFrom(await LoginAsync());
        await LoginAsync();
        var id = (await ReadSessionsAsync())[0].UserId;

        // Act
        var response = await LogoutAllAsync(token);

        // Assert
        Assert.Equal(204, (int)response.StatusCode);
        AssertEvent(LogLevel.Information, $"Saída de todos os aparelhos da conta {id}. Sessões encerradas: 2.");
    }

    [Fact]
    public async Task Senha_atual_errada_e_pausa_sao_registradas_com_o_id_da_conta()
    {
        // Arrange
        var token = await OpenSessionAsync();
        var id = Assert.Single(await ReadSessionsAsync()).UserId;

        // Act
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await ChangePasswordAsync(token, WrongPassword);
        }

        // Assert
        Assert.Equal(5, Logs.Entries.Count(entry =>
            entry.Level == LogLevel.Information
            && entry.Message == $"Senha atual errada na troca de senha da conta {id}."));
        AssertEvent(
            LogLevel.Warning, $"Troca de senha da conta {id} pausada por 5 minutos depois de 5 erros seguidos.");
    }

    [Theory]
    [InlineData("change-password")]
    [InlineData("logout-all")]
    public async Task Reuso_de_token_nas_duas_rotas_e_registrado_como_aviso(string action)
    {
        // Arrange
        var token = await OpenSessionAsync();
        await RefreshAsync(token);
        var id = Assert.Single(await ReadSessionsAsync()).UserId;
        Now = Start + TimeSpan.FromSeconds(11);

        // Act
        var response = action == "change-password" ? await ChangePasswordAsync(token) : await LogoutAllAsync(token);

        // Assert
        Assert.Equal(401, (int)response.StatusCode);
        AssertEvent(
            LogLevel.Warning,
            $"Token de renovação reapresentado depois da troca: a sessão da conta {id} foi revogada.");
    }

    // O fluxo completo, com o log no nível mais detalhado: nenhum segredo, carimbo ou hash aparece em nenhuma entrada.
    [Fact]
    public async Task O_fluxo_completo_da_troca_e_da_saida_de_todos_nao_leva_segredo_ao_log()
    {
        // Arrange
        Settings[PasswordChangeLimitKey] = "100";
        const string shortPassword = "curta-demais";
        var tokens = new List<string>();
        var stored = new List<string>();
        var statuses = new List<int>();

        async Task<HttpResponseMessage> Track(Task<HttpResponseMessage> request)
        {
            var response = await request;
            statuses.Add((int)response.StatusCode);
            return response;
        }

        // Devolve o cookie, e guarda ele e o token de acesso entre os segredos.
        async Task<string> Keep(Task<HttpResponseMessage> request)
        {
            var response = await Track(request);
            var data = (await ReadJsonAsync(response)).GetProperty("data");
            tokens.Add(data.GetProperty("accessToken").GetString()!);
            tokens.Add(TokenFrom(response));
            return tokens[^1];
        }

        // Os valores que a conta tem no banco em cada momento.
        async Task RememberAccountAsync()
        {
            var user = await UseDatabaseAsync(context => context.Users.AsNoTracking().SingleAsync(CancellationToken));
            stored.AddRange([user.PasswordHash!, user.SecurityStamp!, user.ConcurrencyStamp!]);
        }

        // Act
        var first = await Keep(RegisterAsync());
        var second = await Keep(LoginAsync());
        await RememberAccountAsync();
        await Track(ChangePasswordAsync(first, newPassword: shortPassword));
        await Track(ChangePasswordAsync(first, newPassword: Password));
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await Track(ChangePasswordAsync(first, WrongPassword));
        }

        await Track(ChangePasswordAsync(first));
        var changed = await Keep(ChangePasswordAsync(second));
        await RememberAccountAsync();
        await Track(RefreshAsync(first));
        await Track(ChangePasswordAsync(second, NewPassword, Password));
        await Track(LoginAsync());
        var third = await Keep(LoginAsync(password: NewPassword));
        Now = Start + TimeSpan.FromSeconds(11);
        await Track(ChangePasswordAsync(second, NewPassword, Password));
        await Track(LogoutAllAsync(changed));
        await Track(LogoutAllAsync(third));
        await Track(LogoutAllAsync(third));
        var id = (await ReadSessionsAsync())[0].UserId;

        // Assert
        Assert.Equal(
            [201, 200, 400, 400, 400, 400, 400, 400, 400, 429, 200, 401, 409, 401, 200, 401, 401, 204, 401], statuses);
        AssertEvent(LogLevel.Information, $"Senha atual errada na troca de senha da conta {id}.");
        AssertEvent(
            LogLevel.Warning, $"Troca de senha da conta {id} pausada por 5 minutos depois de 5 erros seguidos.");
        AssertEvent(LogLevel.Information, $"Senha trocada na conta {id}. Outras sessões encerradas: 1.");
        AssertEvent(
            LogLevel.Warning,
            $"Token de renovação reapresentado depois da troca: a sessão da conta {id} foi revogada.");
        AssertEvent(LogLevel.Information, $"Saída de todos os aparelhos da conta {id}. Sessões encerradas: 1.");

        // Prova que a captura viu os comandos ao banco, e não só os eventos de segurança.
        Assert.Contains(Logs.Entries, entry => entry.Category == "Microsoft.EntityFrameworkCore.Database.Command");
        Assert.Contains(Logs.Entries, entry => entry.Level == LogLevel.Trace);
        var everything = string.Join('\n', Logs.Entries.Select(entry => entry.Everything));
        string[] secrets = [Password, NewPassword, WrongPassword, shortPassword, Email, .. tokens, .. stored];
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, everything, StringComparison.OrdinalIgnoreCase));
    }

    private void AssertEvent(LogLevel level, string message) =>
        Assert.Contains(Logs.Entries, entry => entry.Level == level && entry.Message == message);
}
