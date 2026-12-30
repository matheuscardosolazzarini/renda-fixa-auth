using Npgsql;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-22 e RN-23 com vários pedidos da mesma sessão.
public sealed class SessionConcurrencyTests(PostgreSqlFixture postgres) : ConcurrencyTestBase(postgres)
{
    [Fact]
    public async Task Duas_trocas_juntas_na_mesma_sessao_dao_um_200_e_um_409_com_uma_senha_so()
    {
        // Arrange
        var token = await OpenSessionAsync();
        string[] passwords = ["senha do primeiro pedido", "senha do segundo pedido"];

        // Act
        Gate.Close();
        var changing = Task.WhenAll(
            ChangePasswordAsync(token, Password, passwords[0]), ChangePasswordAsync(token, Password, passwords[1]));
        await Gate.ArrivedAsync(2);
        Gate.Open();
        var changes = await changing;

        // Assert
        Assert.Equal([200, 409], Statuses(changes).Order());
        var winner = (int)changes[0].StatusCode == 200 ? 0 : 1;
        await AssertRefusalAsync(changes[1 - winner], 409, JustExchangedMessage);
        Assert.Empty(SetCookies(changes[1 - winner]));
        var session = Assert.Single(await ReadSessionsAsync());
        Assert.Equal(2, session.Tokens.Count);
        Assert.Equal([HashOf(TokenFrom(changes[winner]))], await ReadValidTokenHashesAsync());
        Assert.Equal(200, (int)(await LoginAsync(password: passwords[winner])).StatusCode);
        Assert.Equal(401, (int)(await LoginAsync(password: passwords[1 - winner])).StatusCode);
        Assert.Equal(0, await CountDeadlocksAsync());
    }

    // Qualquer um dos dois pode travar primeiro; o que vem depois encontra o token já trocado (RN-10).
    [Fact]
    public async Task Troca_junto_com_uma_renovacao_da_mesma_sessao_da_um_200_e_um_409()
    {
        // Arrange
        var token = await OpenSessionAsync();
        var current = Password;

        for (var round = 0; round < 3; round++)
        {
            var next = $"{NewPassword} {round}";

            // Act
            Gate.Close();
            var changing = ChangePasswordAsync(token, current, next);
            await Gate.ArrivedAsync(1);
            Gate.HoldSessions = true;
            var renewing = RefreshAsync(token);
            await Gate.ArrivedAsync(1);
            Gate.Open();
            var change = await changing;
            var renewal = await renewing;

            // Assert
            Assert.Equal([200, 409], Statuses(change, renewal).Order());
            var changed = (int)change.StatusCode == 200;
            await AssertRefusalAsync(changed ? renewal : change, 409, JustExchangedMessage);
            token = TokenFrom(changed ? change : renewal);
            Assert.Equal([HashOf(token)], await ReadValidTokenHashesAsync());
            Assert.Equal(0, Assert.Single(await ReadSessionsAsync()).PasswordFailures);
            current = changed ? next : current;
        }

        Assert.Equal(200, (int)(await LoginAsync(password: current)).StatusCode);
        Assert.Equal(0, await CountDeadlocksAsync());
    }

    [Fact]
    public async Task Vinte_senhas_erradas_ao_mesmo_tempo_dao_cinco_400_e_quinze_429_da_pausa()
    {
        // Arrange
        const int attempts = 20;
        var token = await OpenSessionAsync();

        // Act: as vinte conferem a senha antes de qualquer erro ser contado.
        Gate.Close();
        var failing = Task.WhenAll(
            Enumerable.Range(0, attempts).Select(_ => ChangePasswordAsync(token, WrongPassword)));
        await Gate.ArrivedAsync(attempts);
        Gate.Open();
        var responses = await failing;

        // Assert
        Assert.Equal(
            [.. Enumerable.Repeat(400, 5), .. Enumerable.Repeat(429, 15)], Statuses(responses).Order());
        foreach (var response in responses)
        {
            if ((int)response.StatusCode == 400)
            {
                await AssertRefusalAsync(response, 400, WrongCurrentMessage, "currentPassword");
            }
            else
            {
                await AssertRefusalAsync(response, 429, PausedMessage);
                Assert.Equal("300", Header(response, "Retry-After"));
            }

            Assert.Empty(SetCookies(response));
        }

        var session = Assert.Single(await ReadSessionsAsync());
        Assert.Equal(
            (0, (DateTimeOffset?)(Start + TimeSpan.FromMinutes(5)), (DateTimeOffset?)null),
            (session.PasswordFailures, session.PasswordPausedUntil, session.RevokedAt));
        Assert.Equal([HashOf(token)], await ReadValidTokenHashesAsync());
        Assert.Equal(200, (int)(await LoginAsync()).StatusCode);
        Assert.Equal(0, await CountDeadlocksAsync());
    }

    // Sem isto, a contagem zerada dos outros testes poderia ser só uma estatística que ainda não chegou.
    [Fact]
    public async Task A_contagem_de_impasses_enxerga_um_impasse_provocado()
    {
        // Arrange
        await using var first = await OpenUnpooledAsync();
        await using var second = await OpenUnpooledAsync();
        await ExecuteAsync(first, "BEGIN; SELECT pg_advisory_xact_lock(1)");
        await ExecuteAsync(second, "BEGIN; SELECT pg_advisory_xact_lock(2)");

        // Act: cada uma pede a trava da outra.
        var errors = await Task.WhenAll(
            Record.ExceptionAsync(() => ExecuteAsync(first, "SELECT pg_advisory_xact_lock(2)")).AsTask(),
            Record.ExceptionAsync(() => ExecuteAsync(second, "SELECT pg_advisory_xact_lock(1)")).AsTask());
        var deadlocks = await CountDeadlocksAsync();

        // Assert
        var error = Assert.IsType<PostgresException>(Assert.Single(errors, e => e is not null));
        Assert.Equal(PostgresErrorCodes.DeadlockDetected, error.SqlState);
        Assert.Equal(1, deadlocks);
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(CancellationToken);
    }
}
