using Npgsql;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-23 e RN-24 entre aparelhos diferentes da mesma conta.
public sealed class DeviceConcurrencyTests(PostgreSqlFixture postgres) : ConcurrencyTestBase(postgres)
{
    private const int Rounds = 3;

    [Fact]
    public async Task Renovacoes_e_trocas_juntas_de_varios_aparelhos_em_rodadas_deixam_so_a_sessao_de_quem_trocou()
    {
        // Arrange
        await OpenSessionAsync();
        var current = Password;

        for (var round = 0; round < Rounds; round++)
        {
            var devices = await OpenDevicesAsync(4, current);
            string[] passwords = [$"{NewPassword} {round} a", $"{NewPassword} {round} b"];

            // Act: as trocas já conferiram a senha quando as renovações chegam, e todos disputam as travas juntos.
            Gate.Close();
            var changing = Task.WhenAll(
                ChangePasswordAsync(devices[0], current, passwords[0]),
                ChangePasswordAsync(devices[1], current, passwords[1]));
            await Gate.ArrivedAsync(2);
            Gate.HoldSessions = true;
            var renewing = Task.WhenAll(RefreshAsync(devices[2]), RefreshAsync(devices[3]));
            await Gate.ArrivedAsync(2);
            Gate.Open();
            var changes = await changing;
            var renewals = await renewing;

            // Assert
            Assert.Equal([200, 401], Statuses(changes).Order());
            Assert.All(Statuses(renewals), status => Assert.Contains(status, new[] { 200, 401 }));
            var winner = (int)changes[0].StatusCode == 200 ? 0 : 1;
            Assert.Equal([HashOf(TokenFrom(changes[winner]))], await ReadValidTokenHashesAsync());
            current = passwords[winner];
        }

        Assert.Equal(200, (int)(await LoginAsync(password: current)).StatusCode);
        Assert.Equal(0, await CountDeadlocksAsync());
    }

    [Fact]
    public async Task Dois_aparelhos_trocando_a_senha_ao_mesmo_tempo_dao_um_200_e_um_401()
    {
        // Arrange
        await OpenSessionAsync();
        var devices = await OpenDevicesAsync(2, Password);
        string[] passwords = ["senha do primeiro aparelho", "senha do segundo aparelho"];

        // Act
        Gate.Close();
        var changing = Task.WhenAll(
            ChangePasswordAsync(devices[0], Password, passwords[0]),
            ChangePasswordAsync(devices[1], Password, passwords[1]));
        await Gate.ArrivedAsync(2);
        Gate.Open();
        var changes = await changing;

        // Assert
        Assert.Equal([200, 401], Statuses(changes).Order());
        var winner = (int)changes[0].StatusCode == 200 ? 0 : 1;
        await AssertRefusalAsync(changes[1 - winner], 401, EndedMessage);
        AssertCookieDeleted(changes[1 - winner]);
        Assert.Equal([HashOf(TokenFrom(changes[winner]))], await ReadValidTokenHashesAsync());
        Assert.Equal(200, (int)(await LoginAsync(password: passwords[winner])).StatusCode);
        Assert.Equal(401, (int)(await LoginAsync(password: passwords[1 - winner])).StatusCode);
        Assert.Equal(0, await CountDeadlocksAsync());
    }

    // Qualquer um dos dois pode chegar primeiro à conta; o que chega depois encontra a própria sessão encerrada.
    [Fact]
    public async Task Um_aparelho_trocando_e_outro_saindo_de_todos_so_um_da_certo()
    {
        // Arrange
        await OpenSessionAsync();
        var current = Password;

        for (var round = 0; round < Rounds; round++)
        {
            var devices = await OpenDevicesAsync(2, current);
            var next = $"{NewPassword} {round}";

            // Act
            Gate.Close();
            var changing = ChangePasswordAsync(devices[0], current, next);
            var leaving = LogoutAllAsync(devices[1]);
            await Gate.ArrivedAsync(2);
            Gate.Open();
            var change = await changing;
            var logout = await leaving;

            // Assert
            if ((int)change.StatusCode == 200)
            {
                await AssertRefusalAsync(logout, 401, EndedMessage);
                Assert.Equal([HashOf(TokenFrom(change))], await ReadValidTokenHashesAsync());
                current = next;
            }
            else
            {
                await AssertRefusalAsync(change, 401, EndedMessage);
                Assert.Equal(204, (int)logout.StatusCode);
                Assert.Empty(await ReadValidTokenHashesAsync());
            }
        }

        Assert.Equal(200, (int)(await LoginAsync(password: current)).StatusCode);
        Assert.Equal(0, await CountDeadlocksAsync());
    }

    // Os logins já conferiram a senha antiga quando a troca começa, e ela é segurada depois de gravar a senha nova, no
    // fim das outras sessões, por outra conexão que trava uma delas. Soltos aí, sem a trava da conta eles ainda leriam
    // o carimbo antigo, e as sessões deles escapariam do encerramento.
    [Fact]
    public async Task Login_com_a_senha_antiga_no_meio_da_gravacao_da_troca_espera_e_nao_abre_sessao()
    {
        // Arrange
        await OpenSessionAsync();
        var device = (await OpenDevicesAsync(1, Password))[0];
        await using var holder = await OpenUnpooledAsync();
        await using var transaction = await holder.BeginTransactionAsync(CancellationToken);
        await using var hold = new NpgsqlCommand(
            """
            SELECT 1 FROM "SESSIONS"
            WHERE "ID" NOT IN (SELECT "SESSION_ID" FROM "REFRESH_TOKENS" WHERE "TOKEN_HASH" = @hash)
            FOR UPDATE
            """,
            holder, transaction);
        hold.Parameters.AddWithValue("hash", RefreshTokenSecret.HashOf(device));
        await hold.ExecuteNonQueryAsync(CancellationToken);
        Gate.Close();
        var entering = Task.WhenAll(LoginAsync(), LoginAsync(), LoginAsync());
        await Gate.ArrivedAsync(3);
        Gate.StopHolding();
        var changing = ChangePasswordAsync(device, Password);
        await WaitForLockWaitersAsync(1, changing);

        // Act: os logins pedem a conta com a troca no meio da gravação.
        Gate.Open();
        await WaitForLockWaitersAsync(4, entering);
        await transaction.CommitAsync(CancellationToken);
        var change = await changing;
        var logins = await entering;

        // Assert
        Assert.Equal(200, (int)change.StatusCode);
        Assert.Equal([401, 401, 401], Statuses(logins));
        Assert.Equal([HashOf(TokenFrom(change))], await ReadValidTokenHashesAsync());
        Assert.Equal(0, await CountDeadlocksAsync());
    }

    [Fact]
    public async Task Logins_junto_com_a_troca_nao_deixam_de_pe_sessao_aberta_com_a_senha_antiga()
    {
        // Arrange
        await OpenSessionAsync();
        var current = Password;

        for (var round = 0; round < Rounds; round++)
        {
            var device = (await OpenDevicesAsync(1, current))[0];
            var next = $"{NewPassword} {round}";

            // Act: os três logins já conferiram a senha antiga e disputam a conta com a troca. O da senha nova sai
            // junto com eles, e entra ou não conforme leia a conta antes ou depois da gravação.
            Gate.Close();
            var changing = ChangePasswordAsync(device, current, next);
            await Gate.ArrivedAsync(1);
            var entering = Task.WhenAll(
                LoginAsync(password: current), LoginAsync(password: current), LoginAsync(password: current));
            await Gate.ArrivedAsync(3);
            Gate.Open();
            var newLogin = await LoginAsync(password: next);
            var change = await changing;
            var oldLogins = await entering;

            // Assert
            Assert.Equal(200, (int)change.StatusCode);
            Assert.All(Statuses(oldLogins), status => Assert.Contains(status, new[] { 200, 401 }));
            Assert.Contains((int)newLogin.StatusCode, new[] { 200, 401 });
            List<string> expected = [HashOf(TokenFrom(change))];
            if ((int)newLogin.StatusCode == 200)
            {
                expected.Add(HashOf(TokenFrom(newLogin)));
            }

            Assert.Equal(expected.Order(StringComparer.Ordinal), await ReadValidTokenHashesAsync());
            current = next;
        }

        Assert.Equal(200, (int)(await LoginAsync(password: current)).StatusCode);
        Assert.Equal(0, await CountDeadlocksAsync());
    }
}
