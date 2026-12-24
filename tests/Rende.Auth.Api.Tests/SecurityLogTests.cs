using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rende.Auth.Infrastructure.Identity;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-20: um fluxo completo por HTTP, com o log no nível mais detalhado. Só as categorias que escrevem a URL, que pode
// trazer senha, ficam de Warning para cima.
public sealed class SecurityLogTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    private const string UnknownEmail = "ninguem@example.com";
    private const string ExternalEmail = "externa@example.com";

    [Fact]
    public async Task O_fluxo_completo_registra_cada_evento_com_o_id_e_nenhum_segredo()
    {
        // Arrange
        var responses = new List<HttpResponseMessage>();
        var tokens = new List<string>();

        async Task<HttpResponseMessage> Track(Task<HttpResponseMessage> request)
        {
            var response = await request;
            responses.Add(response);
            return response;
        }

        async Task Keep(Task<HttpResponseMessage> request)
        {
            var response = await Track(request);
            Assert.True(response.IsSuccessStatusCode);
            var data = (await ReadJsonAsync(response)).GetProperty("data");
            tokens.Add(data.GetProperty("accessToken").GetString()!);
            tokens.Add(TokenFrom(response));
        }

        // Act
        await Keep(RegisterAsync());
        await Track(RegisterAsync());
        await Keep(LoginAsync());
        // Há quem digite a senha no campo do e-mail.
        await Track(LoginAsync(Password, Password));
        await Track(RegisterAsync("nova@example.com", "curta-demais"));
        await Track(LoginAsync(UnknownEmail));
        var externalId = await CreateExternalAccountAsync();
        await Track(LoginAsync(ExternalEmail));
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await Track(LoginAsync(password: WrongPassword));
        }

        await Track(LoginAsync());
        var first = tokens[1];
        await Keep(RefreshAsync(first));
        Now = Start + TimeSpan.FromSeconds(11);
        await Track(RefreshAsync(first));
        await Track(RefreshAsync(tokens[3]));
        await Track(LogoutAsync(tokens[3]));
        var id = (await ReadSessionsAsync())[0].UserId;

        // Assert
        Assert.Equal(
            [201, 409, 200, 400, 400, 401, 401, 401, 401, 401, 401, 401, 401, 200, 401, 200, 204],
            responses.Select(response => (int)response.StatusCode));

        var entries = Logs.Entries;
        AssertEvent(entries, LogLevel.Information, $"Conta {id} criada.");
        AssertEvent(entries, LogLevel.Information, $"Login certo na conta {id}.");
        AssertEvent(entries, LogLevel.Information, "Login recusado: não há conta com o e-mail informado.");
        AssertEvent(entries, LogLevel.Information, $"Login recusado: a conta {externalId} não tem senha.");
        AssertEvent(entries, LogLevel.Information, $"Login recusado: senha errada na conta {id}.");
        AssertEvent(entries, LogLevel.Information, $"Login recusado: a conta {id} está bloqueada.");
        AssertEvent(entries, LogLevel.Warning, $"Conta {id} bloqueada por 5 minutos depois de 5 erros seguidos.");
        AssertEvent(
            entries, LogLevel.Warning,
            $"Token de renovação reapresentado depois da troca: a sessão da conta {id} foi revogada.");
        AssertEvent(entries, LogLevel.Information, $"Saída da conta {id}.");

        // Prova que a captura viu o resto do serviço, e não só os eventos de segurança.
        Assert.Contains(entries, entry => entry.Category.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal));
        Assert.Contains(
            entries, entry => entry.Category == "Microsoft.EntityFrameworkCore.Database.Command");
        Assert.Contains(entries, entry => entry.Level == LogLevel.Trace);

        var everything = string.Join('\n', entries.Select(entry => entry.Everything));
        var secrets = new List<string>(tokens)
        {
            Password,
            WrongPassword,
            "curta-demais",
            Email,
            UnknownEmail,
            ExternalEmail,
            "nova@example.com",
            ConnectionString,
            File.ReadAllLines(SigningKeyPath)[1],
        };
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, everything, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("Password=", everything, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertEvent(IReadOnlyList<LogEntry> entries, LogLevel level, string message) =>
        Assert.Contains(entries, entry => entry.Level == level && entry.Message == message);

    private async Task<Guid> CreateExternalAccountAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var user = new AuthUser { UserName = ExternalEmail, Email = ExternalEmail };
        var result = await scope.ServiceProvider.GetRequiredService<UserManager<AuthUser>>().CreateAsync(user);
        Assert.True(result.Succeeded);

        return user.Id;
    }
}
