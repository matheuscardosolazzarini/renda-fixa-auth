using System.Buffers.Binary;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Infrastructure.Identity;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-21 por HTTP, com a RN-02 na troca.
public sealed class ChangePasswordEndpointTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    private const string OtherEmail = "outra@example.com";
    private const string DemoEmail = "demo@example.com";
    private const string DemoPassword = "rende-demonstracao";
    private const string DemoMessage = "A senha da conta de demonstração não pode ser trocada.";
    private const string NoPasswordMessage = "Esta conta não tem senha para trocar.";
    private const string CredentialChangedMessage = "A senha desta conta acabou de mudar. Tente de novo.";

    [Fact]
    public async Task Troca_certa_responde_200_com_o_corpo_da_renovacao_e_um_cookie_novo()
    {
        // Arrange
        var token = await OpenSessionAsync();

        // Act
        var response = await ChangePasswordAsync(token);

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal("no-store", Header(response, "Cache-Control"));
        var next = TokenFrom(response);
        Assert.NotEqual(token, next);
        var parts = Assert.Single(SetCookies(response)).Split("; ");
        Assert.Equal(
            ["httponly", "max-age=604800", "path=/api/auth", "samesite=strict", "secure"],
            parts.Skip(1).Order(StringComparer.Ordinal));
        var body = await ReadJsonAsync(response);
        Assert.Equal(["statusCode", "success", "message", "data", "fields"], PropertyNames(body));
        var data = body.GetProperty("data");
        Assert.Equal(["accessToken", "expiresAt", "user"], PropertyNames(data));
        Assert.Equal(Email, data.GetProperty("user").GetProperty("email").GetString());
        Assert.DoesNotContain(next, body.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(200, (int)(await RefreshAsync(next)).StatusCode);
    }

    [Fact]
    public async Task Troca_certa_mantem_esta_sessao_e_encerra_so_as_outras_da_conta()
    {
        // Arrange
        var token = await OpenSessionAsync();
        var before = Assert.Single(await ReadSessionsAsync());
        Now = Start + TimeSpan.FromMinutes(1);
        var other = TokenFrom(await LoginAsync());
        await CreateAccountAsync(OtherEmail);
        var stranger = TokenFrom(await LoginAsync(OtherEmail));

        // Act
        var response = await ChangePasswordAsync(token);

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
        var kept = (await ReadSessionsAsync()).Single(session => session.Id == before.Id);
        Assert.Equal((Start, (DateTimeOffset?)null), (kept.StartedAt, kept.RevokedAt));
        await AssertRefusalAsync(await RefreshAsync(other), 401, EndedMessage);
        Assert.Equal(200, (int)(await RefreshAsync(stranger)).StatusCode);
        Assert.Equal(200, (int)(await RefreshAsync(TokenFrom(response))).StatusCode);
    }

    [Fact]
    public async Task Depois_da_troca_a_senha_antiga_nao_entra_e_a_nova_entra()
    {
        // Arrange
        var token = await OpenSessionAsync();

        // Act
        var response = await ChangePasswordAsync(token);
        var oldPassword = await LoginAsync();
        var newPassword = await LoginAsync(password: NewPassword);

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
        await AssertRefusalAsync(oldPassword, 401, RefusedMessage);
        Assert.Equal(200, (int)newPassword.StatusCode);
        // Formato V3 do Identity: o byte 0 é a versão, e as iterações estão nos bytes 5 a 8.
        var hash = Convert.FromBase64String((await UseDatabaseAsync(context =>
            context.Users.Select(user => user.PasswordHash).SingleAsync(CancellationToken)))!);
        Assert.Equal(220_000u, BinaryPrimitives.ReadUInt32BigEndian(hash.AsSpan(5, 4)));
    }

    [Fact]
    public async Task A_troca_nao_recomeca_o_teto_de_30_dias()
    {
        // Arrange
        var token = await OpenSessionAsync();
        foreach (var day in new[] { 6, 12, 18, 24 })
        {
            Now = Start + TimeSpan.FromDays(day);
            token = TokenFrom(await RefreshAsync(token));
        }

        // Act
        Now = Start + TimeSpan.FromDays(27);
        var response = await ChangePasswordAsync(token);

        // Assert: faltam 3 dias para o teto, menos que os 7 sem uso.
        Assert.Equal(200, (int)response.StatusCode);
        Assert.Contains("max-age=259200", Assert.Single(SetCookies(response)).Split("; "));
        Assert.Equal(Start, Assert.Single(await ReadSessionsAsync()).StartedAt);
        Now = Start + TimeSpan.FromDays(30);
        await AssertRefusalAsync(await RefreshAsync(TokenFrom(response)), 401, EndedMessage);
    }

    [Theory]
    [InlineData("refresh")]
    [InlineData("change-password")]
    [InlineData("logout-all")]
    public async Task O_cookie_anterior_responde_409_sem_mexer_nele_ate_10_segundos(string action)
    {
        // Arrange
        var token = await OpenSessionAsync();
        var next = TokenFrom(await ChangePasswordAsync(token));
        Now = Start + TimeSpan.FromSeconds(10);

        // Act
        var response = action switch
        {
            "refresh" => await RefreshAsync(token),
            "change-password" => await ChangePasswordAsync(token, NewPassword, Password),
            _ => await LogoutAllAsync(token),
        };

        // Assert
        await AssertRefusalAsync(response, 409, JustExchangedMessage);
        Assert.Empty(SetCookies(response));
        Assert.Equal(200, (int)(await RefreshAsync(next)).StatusCode);
    }

    [Fact]
    public async Task Sem_cookie_ou_com_token_desconhecido_responde_401_e_apaga_o_cookie()
    {
        // Arrange
        await OpenSessionAsync();
        var before = await SnapshotDatabaseAsync();

        // Act
        var withoutCookie = await ChangePasswordAsync(null);
        var unknown = await ChangePasswordAsync("token-que-ninguem-emitiu");

        // Assert
        foreach (var response in new[] { withoutCookie, unknown })
        {
            await AssertRefusalAsync(response, 401, EndedMessage);
            AssertCookieDeleted(response);
        }

        Assert.Equal(before, await SnapshotDatabaseAsync());
    }

    [Theory]
    [InlineData("vencida")]
    [InlineData("encerrada")]
    public async Task Sessao_que_nao_vale_responde_401_apaga_o_cookie_e_nao_troca_a_senha(string situation)
    {
        // Arrange
        var token = await OpenSessionAsync();
        if (situation == "vencida")
        {
            Now = Start + TimeSpan.FromDays(7);
        }
        else
        {
            await LogoutAsync(token);
        }

        // Act
        var response = await ChangePasswordAsync(token);

        // Assert
        await AssertRefusalAsync(response, 401, EndedMessage);
        AssertCookieDeleted(response);
        Assert.Equal(200, (int)(await LoginAsync()).StatusCode);
    }

    [Fact]
    public async Task Token_antigo_depois_de_10_segundos_revoga_a_sessao_e_nao_troca_a_senha()
    {
        // Arrange
        var token = await OpenSessionAsync();
        var next = TokenFrom(await RefreshAsync(token));
        Now = Start + TimeSpan.FromSeconds(10) + Instant;

        // Act
        var response = await ChangePasswordAsync(token);

        // Assert
        await AssertRefusalAsync(response, 401, EndedMessage);
        AssertCookieDeleted(response);
        await AssertRefusalAsync(await RefreshAsync(next), 401, EndedMessage);
        Assert.Equal(200, (int)(await LoginAsync()).StatusCode);
    }

    public static TheoryData<string, string, string> FieldRefusals()
    {
        var data = new TheoryData<string, string, string>();
        const string current = "currentPassword";
        const string next = "newPassword";
        const string missingCurrent = "Informe a senha atual.";
        const string missingNew = "Informe a senha nova.";
        const string tooShort = "A senha precisa ter pelo menos 15 caracteres.";
        const string tooLong = "A senha pode ter no máximo 128 caracteres.";
        const string common = "Esta senha é muito comum. Escolha outra.";
        const string sameAsEmail = "A senha não pode ser igual ao e-mail.";
        const string same = "A senha nova precisa ser diferente da atual.";
        var valid = $"\"newPassword\":\"{NewPassword}\"";
        var right = $"\"currentPassword\":\"{Password}\"";
        string WithNew(string value) => $$"""{{{right}},"newPassword":"{{value}}"}""";

        data.Add($$"""{{{valid}}}""", missingCurrent, current);
        data.Add($$"""{"currentPassword":null,{{valid}}}""", missingCurrent, current);
        data.Add($$"""{"currentPassword":"",{{valid}}}""", missingCurrent, current);
        data.Add($$"""{"currentPassword":"                    ",{{valid}}}""", missingCurrent, current);
        // Com as duas sem informar, sai só o primeiro problema.
        data.Add("{}", missingCurrent, current);
        data.Add($$"""{{{right}}}""", missingNew, next);
        data.Add($$"""{{{right}},"newPassword":null}""", missingNew, next);
        data.Add(WithNew(""), missingNew, next);
        data.Add(WithNew("                    "), missingNew, next);
        data.Add(WithNew("14 caracteres!"), tooShort, next);
        data.Add(WithNew(new string('a', 129)), tooLong, next);
        data.Add(WithNew("ILoveYouILoveYou"), common, next);
        data.Add(WithNew("ILOVEYOUILOVEYOU"), common, next);
        data.Add(WithNew(Email), sameAsEmail, next);
        data.Add(WithNew(Email.ToUpperInvariant()), sameAsEmail, next);
        data.Add(WithNew(Password), same, next);

        return data;
    }

    [Theory]
    [MemberData(nameof(FieldRefusals))]
    public async Task Campo_recusado_responde_400_sem_gastar_tentativa_nem_mudar_nada(
        string body, string message, string field)
    {
        // Arrange
        var token = await OpenSessionAsync();
        var before = await SnapshotDatabaseAsync();

        // Act
        var response = await SendBodyAsync(token, body);

        // Assert
        await AssertRefusalAsync(response, 400, message, field);
        Assert.Empty(SetCookies(response));
        Assert.Equal(before, await SnapshotDatabaseAsync());
    }

    [Fact]
    public async Task Senha_atual_errada_responde_400_e_conta_a_tentativa_sem_mudar_a_senha()
    {
        // Arrange
        var token = await OpenSessionAsync();

        // Act
        var response = await ChangePasswordAsync(token, WrongPassword);

        // Assert
        await AssertRefusalAsync(response, 400, WrongCurrentMessage, "currentPassword");
        Assert.Empty(SetCookies(response));
        Assert.Equal(1, Assert.Single(await ReadSessionsAsync()).PasswordFailures);
        Assert.Equal(200, (int)(await LoginAsync()).StatusCode);
        Assert.Equal(200, (int)(await RefreshAsync(token)).StatusCode);
    }

    [Theory]
    [InlineData("15 caracteres!!")]
    [InlineData("128")]
    [InlineData("CAVALO BATERIA GRAMPO AZUL")]
    public async Task Senha_nova_dentro_da_RN_02_e_aceita(string newPassword)
    {
        // Arrange
        newPassword = newPassword == "128" ? new string('a', 128) : newPassword;
        var token = await OpenSessionAsync();

        // Act
        var response = await ChangePasswordAsync(token, newPassword: newPassword);

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal(200, (int)(await LoginAsync(password: newPassword)).StatusCode);
    }

    // A RN-02 é da senha que se cria: a atual só é conferida com o hash. A curta não serve de caso aqui, porque o
    // Identity não deixa criar a conta com ela.
    [Theory]
    [InlineData("129")]
    [InlineData("ILoveYouILoveYou")]
    public async Task Senha_atual_fora_da_RN_02_e_conferida_normalmente(string current)
    {
        // Arrange
        current = current == "129" ? new string('a', 129) : current;
        await CreateAccountAsync(password: current);
        var token = TokenFrom(await LoginAsync(password: current));

        // Act
        var response = await ChangePasswordAsync(token, current);

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
    }

    [Theory]
    [InlineData("""{"currentPassword":1,"newPassword":"x"}""", "a senha atual", "currentPassword")]
    [InlineData("""{"CurrentPassword":{},"newPassword":"x"}""", "a senha atual", "currentPassword")]
    [InlineData("""{"currentPassword":["tZq9-segredo"]}""", "a senha atual", "currentPassword")]
    [InlineData("""{"currentPassword":"\ud800tZq9-segredo"}""", "a senha atual", "currentPassword")]
    [InlineData("""{"newPassword":true}""", "a senha nova", "newPassword")]
    [InlineData("""{"newPassword":["tZq9-segredo"]}""", "a senha nova", "newPassword")]
    [InlineData("""{"newPassword":"\udc00tZq9-segredo"}""", "a senha nova", "newPassword")]
    [InlineData("""{"currentPassword":tZq9-segredo}""", "a senha atual", "currentPassword")]
    public async Task Campo_ilegivel_responde_400_com_o_rotulo_dele_e_nao_vai_ao_log(
        string body, string label, string field)
    {
        // Arrange
        var token = await OpenSessionAsync();
        var before = await SnapshotDatabaseAsync();

        // Act
        var response = await SendBodyAsync(token, body);

        // Assert
        await AssertRefusalAsync(response, 400, $"Confira {label}: o valor enviado não é válido.", field);
        Assert.Empty(SetCookies(response));
        Assert.Equal(before, await SnapshotDatabaseAsync());
        Assert.DoesNotContain(
            "Zq9", await response.Content.ReadAsStringAsync(CancellationToken), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Logs.Entries, entry =>
            entry.Everything.Contains("Zq9", StringComparison.OrdinalIgnoreCase));
    }

    // RN-21: o corpo que não dá para ler vem antes de tudo, inclusive de quem está sem sessão.
    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{")]
    [InlineData("[]")]
    public async Task Corpo_ilegivel_responde_400_antes_de_conferir_a_sessao(string body)
    {
        // Arrange
        string? noCookie = null;

        // Act
        var response = await SendBodyAsync(noCookie, body);

        // Assert
        await AssertRefusalAsync(response, 400, "Não conseguimos ler os dados enviados. Confira e tente de novo.");
        Assert.Empty(SetCookies(response));
    }

    [Theory]
    [InlineData(DemoEmail)]
    [InlineData("DEMO@EXAMPLE.COM")]
    public async Task Conta_de_demonstracao_responde_403_antes_dos_campos(string configuredEmail)
    {
        // Arrange: a conta existe antes, escrita em minúsculas, e a partida com a configuração não a muda.
        await CreateBeforeStartupAsync(DemoEmail, DemoPassword);
        Settings["DemoUser:Email"] = configuredEmail;
        Settings["DemoUser:Password"] = DemoPassword;
        var token = TokenFrom(await LoginAsync(DemoEmail, DemoPassword));
        var before = await SnapshotDatabaseAsync();

        // Act
        var complete = await ChangePasswordAsync(token, DemoPassword);
        var empty = await ChangePasswordAsync(token, null, null);

        // Assert
        foreach (var response in new[] { complete, empty })
        {
            await AssertRefusalAsync(response, 403, DemoMessage);
            Assert.Empty(SetCookies(response));
        }

        Assert.Equal(before, await SnapshotDatabaseAsync());
    }

    [Fact]
    public async Task Sem_usuario_de_demonstracao_a_mesma_conta_troca_a_senha()
    {
        // Arrange
        await CreateAccountAsync(DemoEmail, DemoPassword);
        var token = TokenFrom(await LoginAsync(DemoEmail, DemoPassword));

        // Act
        var response = await ChangePasswordAsync(token, DemoPassword);

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
    }

    [Fact]
    public async Task Conta_sem_senha_responde_403_antes_dos_campos_e_continua_sem_senha()
    {
        // Arrange
        const string token = "token-da-conta-sem-senha";
        await CreateAccountWithoutPasswordAsync(token);

        // Act
        var complete = await ChangePasswordAsync(token);
        var empty = await ChangePasswordAsync(token, null, null);

        // Assert
        foreach (var response in new[] { complete, empty })
        {
            await AssertRefusalAsync(response, 403, NoPasswordMessage);
            Assert.Empty(SetCookies(response));
        }

        Assert.Null(await UseDatabaseAsync(context =>
            context.Users.Select(user => user.PasswordHash).SingleAsync(CancellationToken)));
        Assert.Equal(200, (int)(await RefreshAsync(token)).StatusCode);
    }

    // D-18: nenhuma operação do serviço chega aqui, só uma mudança direta no banco.
    [Theory]
    [InlineData(Password)]
    [InlineData(WrongPassword)]
    public async Task Credencial_mudada_no_meio_responde_409_sem_contar_erro_nem_gravar(string current)
    {
        // Arrange
        var calls = new HasherCalls();
        ConfigureServices = services => PasswordHasherStub.Register(services, calls);
        var token = await OpenSessionAsync();
        var hash = await UseDatabaseAsync(context =>
            context.Users.Select(user => user.PasswordHash).SingleAsync(CancellationToken));
        calls.DuringVerification = () => Execute("""UPDATE "USERS" SET "SECURITY_STAMP" = 'carimbo-novo'""");

        // Act
        var response = await ChangePasswordAsync(token, current);

        // Assert
        await AssertRefusalAsync(response, 409, CredentialChangedMessage);
        Assert.Empty(SetCookies(response));
        Assert.Equal(hash, await UseDatabaseAsync(context =>
            context.Users.Select(user => user.PasswordHash).SingleAsync(CancellationToken)));
        var session = Assert.Single(await ReadSessionsAsync());
        Assert.Equal((0, (DateTimeOffset?)null), (session.PasswordFailures, session.RevokedAt));
        Assert.Equal(200, (int)(await RefreshAsync(token)).StatusCode);
    }

    private Task<HttpResponseMessage> SendBodyAsync(string? token, string body) => SendAsync(
        HttpMethod.Post, "/api/auth/change-password", new StringContent(body, Encoding.UTF8, "application/json"),
        token);

    // Tudo o que uma troca mudaria.
    private async Task<string> SnapshotDatabaseAsync()
    {
        var users = await UseDatabaseAsync(context => context.Users.AsNoTracking().OrderBy(user => user.Email)
            .Select(user => $"{user.PasswordHash} {user.SecurityStamp}").ToListAsync(CancellationToken));
        var sessions = (await ReadSessionsAsync()).Select(session =>
            $"{session.Id} {session.RevokedAt} {session.LastUsedAt} {session.PasswordFailures} "
            + $"{session.PasswordPausedUntil} {session.Tokens.Count}");

        return string.Join('\n', users.Concat(sessions));
    }

    // Por uma instância anterior, sem a configuração que o teste ainda vai acrescentar.
    private async Task CreateBeforeStartupAsync(string email, string password)
    {
        await using var scope = NewFactory().Services.CreateAsyncScope();
        Assert.True(EmailAddress.TryCreate(email, out var address));
        Assert.NotNull(await scope.ServiceProvider.GetRequiredService<IAccountService>()
            .CreateAsync(address, password));
    }

    // A conta sem senha não tem como entrar: a sessão dela é gravada direto no banco.
    private async Task CreateAccountWithoutPasswordAsync(string token)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var user = new AuthUser { UserName = Email, Email = Email };
        var result = await scope.ServiceProvider.GetRequiredService<UserManager<AuthUser>>().CreateAsync(user);
        Assert.True(result.Succeeded);
        var session = Guid.NewGuid();

        Execute(
            """
            INSERT INTO "SESSIONS" ("ID", "USER_ID", "STARTED_AT", "LAST_USED_AT") VALUES (@session, @user, @now, @now);
            INSERT INTO "REFRESH_TOKENS" ("ID", "SESSION_ID", "TOKEN_HASH") VALUES (@token, @session, @hash);
            """,
            new NpgsqlParameter("session", session),
            new NpgsqlParameter("user", user.Id),
            new NpgsqlParameter("now", Now),
            new NpgsqlParameter("token", Guid.NewGuid()),
            new NpgsqlParameter("hash", RefreshTokenSecret.HashOf(token)));
    }

    // Por outra conexão, fora do serviço.
    private void Execute(string sql, params NpgsqlParameter[] parameters)
    {
        using var connection = new NpgsqlConnection(ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddRange(parameters);
        Assert.True(command.ExecuteNonQuery() > 0);
    }
}
