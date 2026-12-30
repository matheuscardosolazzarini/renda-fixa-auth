using Npgsql;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// D-18 por HTTP: o mesmo trabalho e, quando a gravação recusa as duas, a mesma resposta para a senha certa e a errada.
public sealed class PasswordChangeInterferenceTests : ApiTestBase
{
    private const string PauseDuringHash = "pausa gravada durante o hash";
    private const string RenewalDuringHash = "token renovado durante o hash";

    private readonly HasherCalls _calls = new();

    public PasswordChangeInterferenceTests(PostgreSqlFixture postgres)
        : base(postgres) => ConfigureServices = services => PasswordHasherStub.Register(services, _calls);

    [Theory]
    [InlineData("nenhuma", 200, 400)]
    [InlineData(PauseDuringHash, 429, 429)]
    [InlineData(RenewalDuringHash, 409, 409)]
    public async Task Troca_confere_um_hash_e_calcula_um_com_a_senha_certa_e_a_errada(
        string interference, int rightStatus, int wrongStatus)
    {
        // Arrange: uma sessão para cada senha, para uma recusa não mudar o que a outra encontra.
        var first = await OpenSessionAsync();
        var second = TokenFrom(await LoginAsync());

        // Act
        var (right, rightWork) = await ChangeWhileAsync(interference, first, Password);
        // A troca certa sem interferência encerra a outra sessão: ela precisa de outra, com a senha nova.
        var succeeded = (int)right.StatusCode == 200;
        if (succeeded)
        {
            second = TokenFrom(await LoginAsync(password: NewPassword));
        }

        var (wrong, wrongWork) = await ChangeWhileAsync(interference, second, WrongPassword);

        // Assert
        Assert.Equal((rightStatus, wrongStatus), ((int)right.StatusCode, (int)wrong.StatusCode));
        Assert.Equal((1, 1), rightWork);
        Assert.Equal((1, 1), wrongWork);
        if (rightStatus == wrongStatus)
        {
            var expected = await SnapshotAsync(right);
            var actual = await SnapshotAsync(wrong);
            Assert.Equal(expected.Headers, actual.Headers);
            Assert.Equal(expected.Body, actual.Body);
            Assert.All(await ReadSessionsAsync(), session => Assert.Equal(0, session.PasswordFailures));
            Assert.Equal(200, (int)(await LoginAsync()).StatusCode);
        }
    }

    // A resposta da troca e quantas conferências e cálculos de hash ela fez, sem contar o que a preparou.
    private async Task<(HttpResponseMessage Response, (int Verified, int Hashed) Work)> ChangeWhileAsync(
        string interference, string token, string currentPassword)
    {
        var verified = _calls.Verified;
        var hashed = _calls.Hashed;
        _calls.DuringVerification = () =>
        {
            _calls.DuringVerification = null;
            Interfere(interference, token);
        };

        var response = await ChangePasswordAsync(token, currentPassword);

        return (response, (_calls.Verified - verified, _calls.Hashed - hashed));
    }

    // Roda dentro da conferência do hash, depois da consulta e antes da gravação.
    private void Interfere(string interference, string token)
    {
        if (interference == PauseDuringHash)
        {
            using var connection = new NpgsqlConnection(ConnectionString);
            connection.Open();
            using var command = new NpgsqlCommand(
                """
                UPDATE "SESSIONS" SET "PASSWORD_PAUSED_UNTIL" = @until
                WHERE "ID" = (SELECT "SESSION_ID" FROM "REFRESH_TOKENS" WHERE "TOKEN_HASH" = @hash)
                """,
                connection);
            command.Parameters.AddWithValue("until", Now + TimeSpan.FromMinutes(5));
            command.Parameters.AddWithValue("hash", RefreshTokenSecret.HashOf(token));
            Assert.Equal(1, command.ExecuteNonQuery());
        }
        else if (interference == RenewalDuringHash)
        {
            // Outra aba, no pool de threads, para o bloqueio não prender o contexto de sincronização do xUnit.
            var renewal = Task.Run(() => RefreshAsync(token)).GetAwaiter().GetResult();
            Assert.Equal(200, (int)renewal.StatusCode);
        }
    }

    // A resposta inteira, menos o que varia com a hora.
    private static async Task<(string[] Headers, byte[] Body)> SnapshotAsync(HttpResponseMessage response)
    {
        var headers = response.Headers.Concat(response.Content.Headers)
            .Where(header => header.Key != "Date")
            .Select(header => $"{header.Key}: {string.Join(",", header.Value)}")
            .Order(StringComparer.Ordinal)
            .ToArray();

        return (headers, await response.Content.ReadAsByteArrayAsync(CancellationToken));
    }
}
