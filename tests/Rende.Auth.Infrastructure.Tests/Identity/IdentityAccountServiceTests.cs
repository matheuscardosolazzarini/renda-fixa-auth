using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Infrastructure.Identity;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Infrastructure.Tests.Identity;

[Collection("PostgreSQL")]
public sealed class IdentityAccountServiceTests : DatabaseTestBase
{
    private const string Email = "Pessoa@Example.com";
    private const string Password = "cavalo bateria grampo azul";
    private const string WrongPassword = "cavalo bateria grampo rosa";
    private const int Iterations = 220_000;

    private static readonly DateTimeOffset Start = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lockout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Instant = TimeSpan.FromMicroseconds(1);

    private readonly TimeProviderStub _clock = new(Start);
    private readonly HasherCalls _hasher = new();
    private readonly CommandInterceptorStub _commands = new();
    private readonly SaveInterceptorStub _saves = new();
    private readonly LoggerProviderStub _logs = new();
    private ServiceProvider _provider;

    public IdentityAccountServiceTests(PostgreSqlFixture fixture)
        : base(fixture) => _provider = BuildProvider(ConnectionString);

    // RN-01

    [Fact]
    public async Task Conta_criada_volta_com_o_e_mail_como_foi_cadastrado()
    {
        // Arrange
        var email = Email;

        // Act
        var account = await CreateAsync(email, Password);

        // Assert
        Assert.NotNull(account);
        Assert.NotEqual(Guid.Empty, account.Id);
        Assert.Equal(Email, account.Email);
        Assert.Equal(account, await FindAsync(account.Id));
    }

    // RN-23: o carimbo da conta acompanha o resultado, para a abertura da sessão conferir.

    [Fact]
    public async Task Conta_volta_com_o_carimbo_gravado_e_dizendo_que_tem_senha()
    {
        // Arrange
        var created = await CreateAsync(Email, Password);

        // Act
        var authenticated = await AuthenticateAsync(Email, Password);
        var found = await FindAsync(created!.Id);

        // Assert
        var stamp = (await NewContext().Users.SingleAsync(CancellationToken)).SecurityStamp;
        Assert.NotNull(stamp);
        Assert.All(
            new[] { created, authenticated, found },
            account => Assert.Equal((true, stamp), (account!.HasPassword, account.CredentialStamp)));
    }

    [Fact]
    public async Task Conta_sem_senha_e_encontrada_como_sem_senha()
    {
        // Arrange
        var user = await SaveUserAsync(Email);

        // Act
        var account = await FindAsync(user.Id);

        // Assert
        Assert.False(account!.HasPassword);
    }

    // Lido depois da conferência, o carimbo seria o da senha nova, e a sessão abriria com a antiga.
    [Fact]
    public async Task Carimbo_trocado_durante_a_conferencia_nao_entra_na_conta_devolvida()
    {
        // Arrange
        var created = await CreateAsync(Email, Password);
        _hasher.AfterVerify = () => ExecuteNow("""UPDATE "USERS" SET "SECURITY_STAMP" = 'carimbo-novo'""");

        // Act
        var account = await AuthenticateAsync(Email, Password);

        // Assert
        Assert.Equal(created!.CredentialStamp, account!.CredentialStamp);
    }

    [Fact]
    public async Task Id_sem_conta_nao_e_encontrado()
    {
        // Arrange
        await CreateAsync(Email, Password);

        // Act
        var account = await FindAsync(Guid.NewGuid());

        // Assert
        Assert.Null(account);
    }

    [Fact]
    public async Task Maiusculas_trocadas_entram_na_mesma_conta_e_o_e_mail_volta_como_cadastrado()
    {
        // Arrange
        var created = await CreateAsync(Email, Password);

        // Act
        var account = await AuthenticateAsync("pESSOA@eXAMPLE.cOM", Password);

        // Assert
        Assert.Equal(created, account);
        Assert.Equal(Email, account!.Email);
    }

    [Fact]
    public async Task Cadastro_do_mesmo_e_mail_com_maiusculas_trocadas_nao_cria_outra_conta()
    {
        // Arrange
        await CreateAsync(Email, Password);

        // Act
        var second = await CreateAsync("pESSOA@eXAMPLE.cOM", WrongPassword);

        // Assert
        Assert.Null(second);
        Assert.Equal(1, await NewContext().Users.CountAsync(CancellationToken));
    }

    [Fact]
    public async Task Cadastros_simultaneos_com_o_mesmo_e_mail_criam_uma_conta_so()
    {
        // Arrange
        // Os cadastros são segurados na hora de gravar: todos já passaram pela checagem do Identity, e quem decide é
        // o índice único do banco.
        const int attempts = 8;
        _saves.Gate = GateFor(attempts);

        // Act
        var accounts = await Task.WhenAll(Enumerable.Range(0, attempts)
            .Select(_ => Task.Run(() => CreateAsync(Email, Password), CancellationToken)));

        // Assert
        Assert.Single(accounts, a => a is not null);
        Assert.Equal(1, await NewContext().Users.CountAsync(CancellationToken));
    }

    [Theory]
    [InlineData("o'brien@example.com")]
    [InlineData("pessoa+rende@example.com")]
    public async Task E_mail_com_apostrofo_ou_mais_e_aceito(string email)
    {
        // Arrange
        var created = await CreateAsync(email, Password);

        // Act
        var account = await AuthenticateAsync(email, Password);

        // Assert
        Assert.Equal(email, created!.Email);
        Assert.Equal(created, account);
    }

    [Theory]
    [InlineData("PESSOA@EXAMPLE.COM", "OUTRO")]
    [InlineData("OUTRO@EXAMPLE.COM", "PESSOA@EXAMPLE.COM")]
    public async Task Duplicidade_que_o_identity_acusa_responde_null(string normalizedEmail, string normalizedUserName)
    {
        // Arrange
        InsertUserNow(Guid.NewGuid(), normalizedEmail, normalizedUserName);

        // Act
        var account = await CreateAsync(Email, Password);

        // Assert
        Assert.Null(account);
        Assert.Equal(1, await NewContext().Users.CountAsync(CancellationToken));
    }

    [Theory]
    [InlineData("PESSOA@EXAMPLE.COM", "OUTRO")]
    [InlineData("OUTRO@EXAMPLE.COM", "PESSOA@EXAMPLE.COM")]
    public async Task Duplicidade_que_so_o_banco_acusa_responde_null(string normalizedEmail, string normalizedUserName)
    {
        // Arrange
        // A linha concorrente entra depois da checagem do Identity e antes da gravação.
        _saves.BeforeSave = _ => InsertUserNow(Guid.NewGuid(), normalizedEmail, normalizedUserName);

        // Act
        var account = await CreateAsync(Email, Password);

        // Assert
        Assert.Null(account);
        Assert.Equal(1, await NewContext().Users.CountAsync(CancellationToken));
    }

    [Fact]
    public async Task Outra_violacao_de_unicidade_e_excecao_sem_o_e_mail_nem_a_senha()
    {
        // Arrange
        _saves.BeforeSave = context => InsertUserNow(
            context.ChangeTracker.Entries<AuthUser>().Single().Entity.Id, "OUTRO@EXAMPLE.COM", "OUTRO");

        // Act
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => CreateAsync(Email, Password));

        // Assert
        Assert.Equal("PK_USERS", Assert.IsType<PostgresException>(exception.InnerException).ConstraintName);
        AssertDoesNotContain(exception.ToString(), Email, Password);
    }

    [Fact]
    public async Task Erro_do_identity_que_nao_e_duplicidade_e_excecao_sem_o_e_mail_nem_a_senha()
    {
        // Arrange
        var shortPassword = new string('k', 14);

        // Act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateAsync(Email, shortPassword));

        // Assert
        Assert.Contains("PasswordTooShort", exception.Message);
        AssertDoesNotContain(exception.ToString(), Email, shortPassword);
        Assert.Equal(0, await NewContext().Users.CountAsync(CancellationToken));
    }

    [Fact]
    public async Task Senha_de_15_letras_iguais_e_aceita_sem_exigencia_de_composicao()
    {
        // Arrange
        var password = new string('k', 15);

        // Act
        var account = await CreateAsync(Email, password);

        // Assert
        Assert.NotNull(account);
    }

    [Fact]
    public void Modelo_em_execucao_e_o_mesmo_da_migracao()
    {
        // Arrange
        using var scope = _provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        // Act
        var hasPendingChanges = context.Database.HasPendingModelChanges();

        // Assert
        Assert.False(hasPendingChanges);
    }

    // RN-02

    [Fact]
    public async Task Hash_gravado_usa_hmac_sha512_com_220000_iteracoes()
    {
        // Arrange
        await CreateAsync(Email, Password);

        // Act
        var hash = (await NewContext().Users.SingleAsync(CancellationToken)).PasswordHash!;

        // Assert
        Assert.Equal((2u, (uint)Iterations), ReadHashFormat(hash));
    }

    [Fact]
    public async Task Espacos_nas_pontas_fazem_parte_da_senha()
    {
        // Arrange
        const string password = "  cavalo bateria grampo  ";
        var created = await CreateAsync(Email, password);

        // Act
        var trimmed = await AuthenticateAsync(Email, password.Trim());
        var exact = await AuthenticateAsync(Email, password);

        // Assert
        Assert.Null(trimmed);
        Assert.Equal(created, exact);
    }

    // RN-04

    [Theory]
    [InlineData(LoginCase.UnknownAccount)]
    [InlineData(LoginCase.WrongPassword)]
    [InlineData(LoginCase.AccountWithoutPassword)]
    [InlineData(LoginCase.LockedWithWrongPassword)]
    [InlineData(LoginCase.LockedWithRightPassword)]
    public async Task Toda_recusa_faz_uma_busca_uma_conferencia_de_hash_e_um_comando_de_gravacao(LoginCase loginCase)
    {
        // Arrange
        var (email, password) = await ArrangeLoginAsync(loginCase);
        _hasher.Reset();
        _commands.Reset();

        // Act
        var account = await AuthenticateAsync(email, password);

        // Assert
        Assert.Null(account);
        AssertSameWork();
    }

    [Fact]
    public async Task Login_certo_faz_o_mesmo_trabalho_de_uma_recusa()
    {
        // Arrange
        await CreateAsync(Email, Password);
        _hasher.Reset();
        _commands.Reset();

        // Act
        var account = await AuthenticateAsync(Email, Password);

        // Assert
        Assert.NotNull(account);
        AssertSameWork();
    }

    [Theory]
    [InlineData(LoginCase.UnknownAccount)]
    [InlineData(LoginCase.AccountWithoutPassword)]
    public async Task Sem_hash_na_conta_a_conferencia_usa_um_hash_falso_com_as_mesmas_iteracoes(LoginCase loginCase)
    {
        // Arrange
        var (email, password) = await ArrangeLoginAsync(loginCase);
        _hasher.Reset();

        // Act
        await AuthenticateAsync(email, password);

        // Assert
        Assert.Equal((2u, (uint)Iterations), ReadHashFormat(Assert.Single(_hasher.VerifiedHashes)));
    }

    [Fact]
    public async Task Hash_falso_e_gerado_uma_vez_so_e_serve_a_todas_as_contas_inexistentes()
    {
        // Arrange
        _provider.CreateDummyPasswordHash();
        var generatedBeforeAnyLogin = _hasher.Hashed;

        // Act
        await AuthenticateAsync("ninguem@example.com", Password);
        await AuthenticateAsync("outra@example.com", Password);

        // Assert
        Assert.Equal(1, generatedBeforeAnyLogin);
        Assert.Equal(1, _hasher.Hashed);
        Assert.Equal(2, _hasher.VerifiedHashes.Count);
        Assert.Single(_hasher.VerifiedHashes.Distinct());
    }

    // RN-05

    [Fact]
    public async Task Quatro_erros_nao_bloqueiam()
    {
        // Arrange
        var account = await CreateAsync(Email, Password);

        // Act
        await FailAsync(4);

        // Assert
        Assert.Equal((4, null), await ReadLockoutAsync(account!.Id));
        Assert.NotNull(await AuthenticateAsync(Email, Password));
    }

    [Fact]
    public async Task O_quinto_erro_bloqueia_por_5_minutos_e_zera_a_contagem()
    {
        // Arrange
        var account = await CreateAsync(Email, Password);
        await FailAsync(4);

        // Act
        await FailAsync(1);

        // Assert
        Assert.Equal((0, Start + Lockout), await ReadLockoutAsync(account!.Id));
        Assert.Null(await AuthenticateAsync(Email, Password));
    }

    [Fact]
    public async Task Login_certo_zera_a_contagem()
    {
        // Arrange
        var account = await CreateAsync(Email, Password);
        await FailAsync(4);

        // Act
        await AuthenticateAsync(Email, Password);

        // Assert
        Assert.Equal((0, null), await ReadLockoutAsync(account!.Id));
        await FailAsync(4);
        Assert.NotNull(await AuthenticateAsync(Email, Password));
    }

    [Fact]
    public async Task Um_instante_antes_do_fim_do_bloqueio_a_senha_certa_ainda_e_recusada()
    {
        // Arrange
        var account = await CreateAsync(Email, Password);
        await FailAsync(5);
        _clock.Now = Start + Lockout - Instant;

        // Act
        var result = await AuthenticateAsync(Email, Password);

        // Assert
        Assert.Null(result);
        Assert.Equal((0, Start + Lockout), await ReadLockoutAsync(account!.Id));
    }

    [Fact]
    public async Task No_instante_em_que_o_bloqueio_termina_a_senha_certa_entra_com_a_contagem_em_zero()
    {
        // Arrange
        var account = await CreateAsync(Email, Password);
        await FailAsync(5);
        _clock.Now = Start + Lockout;

        // Act
        var result = await AuthenticateAsync(Email, Password);

        // Assert
        Assert.Equal(account, result);
        Assert.Equal(0, (await ReadLockoutAsync(account!.Id)).Failed);
    }

    [Fact]
    public async Task No_instante_em_que_o_bloqueio_termina_o_erro_e_o_primeiro_e_a_data_antiga_some()
    {
        // Arrange
        var account = await CreateAsync(Email, Password);
        await FailAsync(5);
        _clock.Now = Start + Lockout;

        // Act
        await FailAsync(1);

        // Assert
        Assert.Equal((1, null), await ReadLockoutAsync(account!.Id));
    }

    [Theory]
    [InlineData(Password)]
    [InlineData(WrongPassword)]
    public async Task Tentativa_durante_o_bloqueio_nao_conta_nem_estende_o_prazo(string password)
    {
        // Arrange
        var account = await CreateAsync(Email, Password);
        await FailAsync(5);
        _clock.Now = Start + TimeSpan.FromMinutes(3);

        // Act
        var result = await AuthenticateAsync(Email, password);

        // Assert
        Assert.Null(result);
        Assert.Equal((0, Start + Lockout), await ReadLockoutAsync(account!.Id));
    }

    [Fact]
    public async Task Vinte_erros_simultaneos_bloqueiam_a_conta()
    {
        // Arrange
        var account = await CreateAsync(Email, Password);
        _logs.Clear();
        // As vinte são seguradas antes de gravar, para as gravações disputarem a mesma linha.
        const int attempts = 20;
        _commands.UpdateGate = GateFor(attempts);

        // Act
        var results = await Task.WhenAll(Enumerable.Range(0, attempts)
            .Select(_ => Task.Run(() => AuthenticateAsync(Email, WrongPassword), CancellationToken)));

        // Assert
        Assert.All(results, Assert.Null);
        Assert.Equal((0, Start + Lockout), await ReadLockoutAsync(account!.Id));
        Assert.Single(ServiceLogs(), e => e.Level == LogLevel.Warning);
        Assert.Equal(5, ServiceLogs().Count(e => e.Message.Contains("senha errada")));
        Assert.Equal(15, ServiceLogs().Count(e => e.Message.Contains("está bloqueada")));
    }

    [Fact]
    public async Task Senha_certa_nao_entra_se_o_bloqueio_foi_gravado_durante_a_conferencia_do_hash()
    {
        // Arrange
        var account = await CreateAsync(Email, Password);
        _hasher.AfterVerify = () => ExecuteNow(
            """UPDATE "USERS" SET "LOCKOUT_END" = @end WHERE "ID" = @id""",
            new NpgsqlParameter("end", Start + Lockout),
            new NpgsqlParameter("id", account!.Id));

        // Act
        var result = await AuthenticateAsync(Email, Password);

        // Assert
        Assert.Null(result);
        Assert.Equal((0, Start + Lockout), await ReadLockoutAsync(account!.Id));
    }

    [Fact]
    public async Task Bloqueio_e_avaliado_na_hora_lida_depois_da_conferencia_do_hash()
    {
        // Arrange
        var account = await CreateAsync(Email, Password);
        await FailAsync(5);
        _clock.Now = Start + Lockout - Instant;
        // O prazo termina enquanto o hash é conferido.
        _hasher.AfterVerify = () => _clock.Now = Start + Lockout;

        // Act
        var result = await AuthenticateAsync(Email, Password);

        // Assert
        Assert.Equal(account, result);
    }

    [Fact]
    public async Task Bloqueio_vale_mesmo_com_o_lockout_enabled_desligado()
    {
        // Arrange
        var account = await CreateAsync(Email, Password);
        ExecuteNow("""UPDATE "USERS" SET "LOCKOUT_ENABLED" = FALSE""");

        // Act
        await FailAsync(5);

        // Assert
        Assert.Equal((0, Start + Lockout), await ReadLockoutAsync(account!.Id));
        Assert.Null(await AuthenticateAsync(Email, Password));
    }

    // RN-21 e RN-23: conferir a senha atual e calcular o hash da nova

    [Theory]
    [InlineData(Password, true)]
    [InlineData(WrongPassword, false)]
    public async Task A_conferencia_diz_se_a_senha_confere_e_traz_o_carimbo_da_conta(string password, bool matches)
    {
        // Arrange
        var account = await CreateAsync(Email, Password);

        // Act
        var check = await CheckPasswordAsync(account!.Id, password);

        // Assert
        Assert.Equal((matches, account.CredentialStamp), (check!.Matches, check.CredentialStamp));
    }

    [Theory]
    [InlineData(false)] // conta sem senha
    [InlineData(true)] // conta que não existe
    public async Task A_conferencia_sem_conta_ou_sem_senha_devolve_null(bool unknown)
    {
        // Arrange
        var id = unknown ? Guid.NewGuid() : (await SaveUserAsync()).Id;

        // Act
        var check = await CheckPasswordAsync(id, Password);

        // Assert
        Assert.Null(check);
    }

    // Lido depois da conferência, o carimbo poderia ser o da senha nova, e a troca passaria por cima dela.
    [Fact]
    public async Task A_conferencia_le_o_hash_e_o_carimbo_de_uma_vez_e_nao_grava_nada()
    {
        // Arrange
        var account = await CreateAsync(Email, Password);
        _hasher.AfterVerify = () => ExecuteNow("""UPDATE "USERS" SET "SECURITY_STAMP" = 'carimbo-novo'""");
        _commands.Reset();

        // Act
        var check = await CheckPasswordAsync(account!.Id, Password);

        // Assert
        Assert.Equal(account.CredentialStamp, check!.CredentialStamp);
        Assert.Equal(["SELECT"], _commands.Verbs);
    }

    // RN-22: o limite da troca é da sessão; a conta não conta nada, nem deixa de conferir por estar bloqueada.
    [Theory]
    [InlineData(4)]
    [InlineData(5)] // com o login já bloqueado
    public async Task A_conferencia_nao_conta_erro_nem_para_no_bloqueio_do_login(int loginFailures)
    {
        // Arrange
        var account = await CreateAsync(Email, Password);
        await FailAsync(loginFailures);
        var before = await ReadLockoutAsync(account!.Id);

        // Act
        for (var attempt = 0; attempt < 6; attempt++)
        {
            await CheckPasswordAsync(account.Id, WrongPassword);
        }

        var check = await CheckPasswordAsync(account.Id, Password);

        // Assert
        Assert.True(check!.Matches);
        Assert.Equal(before, await ReadLockoutAsync(account.Id));
    }

    [Fact]
    public async Task O_hash_novo_tem_220000_iteracoes_e_sai_sem_tocar_no_banco()
    {
        // Arrange
        await using var scope = _provider.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetRequiredService<IAccountService>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<AuthUser>>();
        _commands.Reset();
        var hashedBefore = _hasher.Hashed;

        // Act
        var hash = accounts.HashPassword(Password);

        // Assert
        Assert.Equal(1, _hasher.Hashed - hashedBefore);
        Assert.Equal((uint)Iterations, ReadHashFormat(hash.Value).Iterations);
        Assert.Equal(
            PasswordVerificationResult.Success,
            hasher.VerifyHashedPassword(new AuthUser(), hash.Value, Password));
        Assert.Empty(_commands.Verbs);
    }

    // RN-20

    [Theory]
    [InlineData(LoginCase.UnknownAccount, "não há conta")]
    [InlineData(LoginCase.WrongPassword, "senha errada")]
    [InlineData(LoginCase.AccountWithoutPassword, "não tem senha")]
    [InlineData(LoginCase.LockedWithWrongPassword, "está bloqueada")]
    [InlineData(LoginCase.LockedWithRightPassword, "está bloqueada")]
    public async Task Cada_recusa_registra_o_motivo_e_o_id_da_conta(LoginCase loginCase, string reason)
    {
        // Arrange
        var (email, password) = await ArrangeLoginAsync(loginCase);
        var id = (await NewContext().Users.SingleOrDefaultAsync(CancellationToken))?.Id;
        _logs.Clear();

        // Act
        await AuthenticateAsync(email, password);

        // Assert
        var entry = Assert.Single(ServiceLogs());
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains("Login recusado", entry.Message);
        Assert.Contains(reason, entry.Message);
        if (loginCase != LoginCase.UnknownAccount)
        {
            Assert.Contains(id.ToString()!, entry.Message);
        }
    }

    [Fact]
    public async Task O_quinto_erro_registra_o_motivo_e_o_bloqueio_em_warning()
    {
        // Arrange
        var account = await CreateAsync(Email, Password);
        await FailAsync(4);
        _logs.Clear();

        // Act
        await FailAsync(1);

        // Assert
        var entries = ServiceLogs();
        Assert.Equal(2, entries.Count);
        Assert.Single(entries, e => e.Level == LogLevel.Information && e.Message.Contains("senha errada"));
        var lockout = Assert.Single(entries, e => e.Level == LogLevel.Warning);
        Assert.Contains("bloqueada", lockout.Message);
        Assert.Contains(account!.Id.ToString(), lockout.Message);
    }

    [Fact]
    public async Task Vencido_um_bloqueio_o_primeiro_erro_sai_como_senha_errada()
    {
        // Arrange
        await CreateAsync(Email, Password);
        await FailAsync(5);
        _clock.Now = Start + Lockout;
        _logs.Clear();

        // Act
        await FailAsync(1);

        // Assert
        var entry = Assert.Single(ServiceLogs());
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains("senha errada", entry.Message);
    }

    // As duas opções do Npgsql, se vierem na connection string, não podem valer.
    [Theory]
    [InlineData("")]
    [InlineData(";Include Error Detail=true")]
    [InlineData(";Log Parameters=true")]
    [InlineData(";Include Error Detail=true;Log Parameters=true")]
    public async Task Nenhum_log_tem_o_e_mail_nem_a_senha(string options)
    {
        // Arrange
        await _provider.DisposeAsync();
        _provider = BuildProvider(ConnectionString + options);
        const string unknownEmail = "ninguem@example.com";
        const string shortPassword = "curta demais";

        // Act
        await CreateAsync(Email, Password);
        await CreateAsync(Email, Password);
        await AuthenticateAsync(Email, Password);
        await AuthenticateAsync(unknownEmail, WrongPassword);
        await FailAsync(5);
        await AuthenticateAsync(Email, Password);
        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateAsync("curta@example.com", shortPassword));
        // O 23505 do banco, que o EF registra com a exceção inteira.
        _saves.BeforeSave = _ => InsertUserNow(Guid.NewGuid(), "CORRIDA@EXAMPLE.COM", "CORRIDA@EXAMPLE.COM");
        Assert.Null(await CreateAsync("corrida@example.com", Password));

        // Assert
        Assert.Contains(_logs.Entries, e => e.Text.Contains("23505"));
        Assert.All(_logs.Entries, e => AssertDoesNotContain(
            e.Text, Email, unknownEmail, "curta@example.com", "corrida@example.com", Password, WrongPassword,
            shortPassword));
    }

    // O log de parâmetros não aparece nos logs deste fluxo: o teste olha a conexão que o contexto de fato usa.
    [Fact]
    public async Task A_conexao_do_contexto_nao_leva_detalhe_de_erro_nem_parametro_ao_log()
    {
        // Arrange
        await _provider.DisposeAsync();
        _provider = BuildProvider(ConnectionString + ";Include Error Detail=true;Log Parameters=true");
        await using var scope = _provider.CreateAsyncScope();

        // Act
        var effective = new NpgsqlConnectionStringBuilder(
            scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.GetConnectionString());

        // Assert
        Assert.False(effective.IncludeErrorDetail);
        Assert.False(effective.LogParameters);
    }

    public override void Dispose()
    {
        _provider.Dispose();
        base.Dispose();
    }

    public enum LoginCase
    {
        UnknownAccount,
        WrongPassword,
        AccountWithoutPassword,
        LockedWithWrongPassword,
        LockedWithRightPassword,
    }

    // A composição real, com o relógio, o contador do hasher e os interceptores por cima.
    private ServiceProvider BuildProvider(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(_logs));
        services.AddInfrastructure(connectionString);
        services.AddSingleton<TimeProvider>(_clock);
        services.AddScoped<IPasswordHasher<AuthUser>>(provider => new PasswordHasherStub(
            new PasswordHasher<AuthUser>(provider.GetRequiredService<IOptions<PasswordHasherOptions>>()), _hasher));
        services.ConfigureDbContext<AuthDbContext>(options => options.AddInterceptors(_commands, _saves));

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    private async Task<Account?> CreateAsync(string email, string password)
    {
        await using var scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAccountService>().CreateAsync(Parse(email), password);
    }

    private async Task<Account?> AuthenticateAsync(string email, string password)
    {
        await using var scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAccountService>()
            .AuthenticateAsync(Parse(email), password);
    }

    private async Task<Account?> FindAsync(Guid id)
    {
        await using var scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAccountService>().FindAsync(id);
    }

    private async Task<PasswordCheck?> CheckPasswordAsync(Guid accountId, string password)
    {
        await using var scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAccountService>()
            .CheckPasswordAsync(accountId, password);
    }

    private async Task FailAsync(int times)
    {
        for (var attempt = 0; attempt < times; attempt++)
        {
            Assert.Null(await AuthenticateAsync(Email, WrongPassword));
        }
    }

    private async Task<(string Email, string Password)> ArrangeLoginAsync(LoginCase loginCase)
    {
        if (loginCase == LoginCase.UnknownAccount)
        {
            return ("ninguem@example.com", Password);
        }

        if (loginCase == LoginCase.AccountWithoutPassword)
        {
            await SaveUserAsync(Email);
            return (Email, Password);
        }

        await CreateAsync(Email, Password);

        if (loginCase == LoginCase.WrongPassword)
        {
            return (Email, WrongPassword);
        }

        await FailAsync(5);

        return (Email, loginCase == LoginCase.LockedWithRightPassword ? Password : WrongPassword);
    }

    private async Task<(int Failed, DateTimeOffset? LockoutEnd)> ReadLockoutAsync(Guid id)
    {
        var user = await NewContext().Users.SingleAsync(u => u.Id == id, CancellationToken);
        return (user.AccessFailedCount, user.LockoutEnd);
    }

    private void AssertSameWork()
    {
        Assert.Single(_hasher.VerifiedHashes);
        Assert.Equal(["SELECT", "UPDATE"], _commands.Verbs);
    }

    private IReadOnlyList<LogEntry> ServiceLogs() =>
        [.. _logs.Entries.Where(e => e.Category == typeof(IdentityAccountService).FullName)];

    private static EmailAddress Parse(string email)
    {
        Assert.True(EmailAddress.TryCreate(email, out var parsed));
        return parsed;
    }

    // Formato V3 do hasher do Identity: um byte de versão, o PRF e as iterações, em big-endian.
    private static (uint Prf, uint Iterations) ReadHashFormat(string hash)
    {
        var bytes = Convert.FromBase64String(hash);
        Assert.Equal(1, bytes[0]);
        return (BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(1)), BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(5)));
    }

    private static void AssertDoesNotContain(string text, params string[] secrets)
    {
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    // Síncrono, para poder rodar de dentro dos dublês, por outra conexão.
    private void ExecuteNow(string sql, params NpgsqlParameter[] parameters)
    {
        using var connection = new NpgsqlConnection(ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddRange(parameters);
        command.ExecuteNonQuery();
    }

    private void InsertUserNow(Guid id, string normalizedEmail, string normalizedUserName) =>
        ExecuteNow(
            """
            INSERT INTO "USERS" ("ID", "NORMALIZED_EMAIL", "NORMALIZED_USER_NAME", "EMAIL_CONFIRMED",
                "PHONE_NUMBER_CONFIRMED", "TWO_FACTOR_ENABLED", "LOCKOUT_ENABLED", "ACCESS_FAILED_COUNT")
            VALUES (@id, @email, @name, FALSE, FALSE, FALSE, TRUE, 0)
            """,
            new NpgsqlParameter("id", id),
            new NpgsqlParameter("email", normalizedEmail),
            new NpgsqlParameter("name", normalizedUserName));

    private sealed class TimeProviderStub(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    // Estado comum às instâncias do decorador, que é criado a cada escopo.
    private sealed class HasherCalls
    {
        private int _hashed;

        public int Hashed => _hashed;

        public ConcurrentQueue<string> VerifiedHashes { get; } = new();

        public Action? AfterVerify { get; set; }

        public void CountHash() => Interlocked.Increment(ref _hashed);

        public void Reset() => VerifiedHashes.Clear();
    }

    // Exceção à regra de não dublar o Identity, autorizada na spec: conta as chamadas e delega ao hasher real.
    private sealed class PasswordHasherStub(IPasswordHasher<AuthUser> real, HasherCalls calls)
        : IPasswordHasher<AuthUser>
    {
        public string HashPassword(AuthUser user, string password)
        {
            calls.CountHash();
            return real.HashPassword(user, password);
        }

        public PasswordVerificationResult VerifyHashedPassword(
            AuthUser user, string hashedPassword, string providedPassword)
        {
            calls.VerifiedHashes.Enqueue(hashedPassword);
            var result = real.VerifyHashedPassword(user, hashedPassword, providedPassword);
            calls.AfterVerify?.Invoke();
            return result;
        }
    }

    private sealed class CommandInterceptorStub : DbCommandInterceptor
    {
        private readonly ConcurrentQueue<string> _commands = new();

        public IEnumerable<string> Verbs => _commands.Select(VerbOf);

        public Func<Task>? UpdateGate { get; set; }

        public void Reset() => _commands.Clear();

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            await ObserveAsync(command);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await ObserveAsync(command);
            return result;
        }

        public override async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            await ObserveAsync(command);
            return result;
        }

        private static string VerbOf(string command) => command.TrimStart().Split([' ', '\r', '\n'])[0];

        private Task ObserveAsync(DbCommand command)
        {
            _commands.Enqueue(command.CommandText);

            return UpdateGate is not null && VerbOf(command.CommandText) == "UPDATE" ? UpdateGate() : Task.CompletedTask;
        }
    }

    private sealed class SaveInterceptorStub : SaveChangesInterceptor
    {
        public Action<DbContext>? BeforeSave { get; set; }

        public Func<Task>? Gate { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            BeforeSave?.Invoke(eventData.Context!);

            if (Gate is not null)
            {
                await Gate();
            }

            return result;
        }
    }

    private sealed record LogEntry(string Category, LogLevel Level, string Message, string Text);

    // Guarda tudo, de qualquer categoria e nível, com os valores estruturados e a exceção inteira.
    private sealed class LoggerProviderStub : ILoggerProvider
    {
        private readonly ConcurrentQueue<LogEntry> _entries = new();

        public IReadOnlyCollection<LogEntry> Entries => _entries;

        public void Clear() => _entries.Clear();

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _entries);

        public void Dispose()
        {
        }

        private sealed class Logger(string category, ConcurrentQueue<LogEntry> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
            {
                entries.Enqueue(new LogEntry(category, LogLevel.Trace, string.Empty, Describe(state)));
                return null;
            }

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                var message = formatter(state, exception);
                entries.Enqueue(new LogEntry(category, logLevel, message, $"{message} {Describe(state)} {exception}"));
            }

            private static string Describe<TState>(TState state) =>
                state is IEnumerable<KeyValuePair<string, object?>> values
                    ? string.Join(" ", values.Select(v => $"{v.Key}={v.Value}"))
                    : $"{state}";
        }
    }
}
