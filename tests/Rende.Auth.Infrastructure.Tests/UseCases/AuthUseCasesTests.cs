using System.Collections.Concurrent;
using System.Data.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Rende.Auth.Application;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Common;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.Passwords;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Application.UseCases;
using Rende.Auth.Domain.Entities;
using Rende.Auth.Domain.ValueObjects;
using Rende.Auth.Infrastructure.Identity;
using Rende.Auth.Infrastructure.Security;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Infrastructure.Tests.UseCases;

// Os casos de uso com as implementações reais e PostgreSQL: prova a composição. As regras, caso a caso, são dos testes
// da Application; o HTTP e o cookie, dos da Api.
[Collection("PostgreSQL")]
public sealed class AuthUseCasesTests : DatabaseTestBase
{
    private const string Email = "Pessoa@Example.com";
    private const string Password = "cavalo bateria grampo azul";
    private const string WrongPassword = "cavalo bateria grampo rosa";
    private const string NewPassword = "girafa lampada tijolo verde";

    private static readonly DateTimeOffset Start = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly TimeProviderStub _clock = new(Start);
    private readonly string _keyFolder = Directory.CreateTempSubdirectory("rende-auth-key-").FullName;
    private readonly List<ServiceProvider> _providers = [];
    private readonly LoggerProviderStub _logs = new();
    private readonly LostCommitStub _commit = new();

    // O que acontece enquanto o hash de uma senha é conferido.
    private Action? _duringVerification;

    // O trabalho pedido ao hasher.
    private int _verifications;
    private int _hashes;

    public AuthUseCasesTests(PostgreSqlFixture fixture)
        : base(fixture)
    {
    }

    [Fact]
    public async Task Cadastro_grava_a_conta_e_a_sessao_so_com_o_hash_do_token()
    {
        // Arrange
        var provider = BuildProvider(registrationEnabled: true);

        // Act
        var response = await RegisterAsync(provider);

        // Assert
        Assert.Equal(201, response.StatusCode);
        var user = await NewContext().Users.SingleAsync(CancellationToken);
        Assert.Equal((user.Id, Email), (response.Data!.Body.User.Id, response.Data.Body.User.Email));
        var session = Assert.Single(await ReadSessionsAsync());
        Assert.Equal(user.Id, session.UserId);
        Assert.Equal(RefreshTokenSecret.HashOf(response.Data.Cookie.Token), Assert.Single(session.Tokens).TokenHash);
    }

    [Fact]
    public async Task Sem_ligar_o_cadastro_ele_vem_fechado()
    {
        // Arrange
        var provider = BuildProvider();

        // Act
        var response = await RegisterAsync(provider);

        // Assert
        Assert.Equal(403, response.StatusCode);
        Assert.Equal(0, await NewContext().Users.CountAsync(CancellationToken));
    }

    [Fact]
    public async Task Usuario_de_demonstracao_e_criado_uma_vez_com_o_cadastro_fechado()
    {
        // Arrange
        var provider = BuildProvider();

        // Act
        var first = await EnsureDemoUserAsync(provider);
        var second = await EnsureDemoUserAsync(provider);

        // Assert
        Assert.True(first.Success);
        Assert.True(second.Success);
        Assert.Equal(1, await NewContext().Users.CountAsync(CancellationToken));
        Assert.Empty(await ReadSessionsAsync());
        Assert.Equal(200, (await LoginAsync(provider, null)).StatusCode);
    }

    [Fact]
    public async Task Login_com_o_cookie_antigo_revoga_aquela_sessao_e_abre_outra()
    {
        // Arrange
        var provider = BuildProvider(registrationEnabled: true);
        var registered = await RegisterAsync(provider);
        _clock.Now = Start + TimeSpan.FromHours(1);

        // Act
        var response = await LoginAsync(provider, registered.Data!.Cookie.Token);

        // Assert
        Assert.Equal(200, response.StatusCode);
        var sessions = await ReadSessionsAsync();
        Assert.Equal(2, sessions.Count);
        Assert.Equal([(DateTimeOffset?)_clock.Now, null], sessions.Select(s => s.RevokedAt));
        Assert.Equal(401, (await RefreshAsync(provider, registered.Data.Cookie.Token)).StatusCode);
        Assert.Equal(200, (await RefreshAsync(provider, response.Data!.Cookie.Token)).StatusCode);
    }

    [Fact]
    public async Task Renovacao_troca_o_token_no_banco()
    {
        // Arrange
        var provider = BuildProvider(registrationEnabled: true);
        var registered = await RegisterAsync(provider);
        _clock.Now = Start + TimeSpan.FromHours(1);

        // Act
        var response = await RefreshAsync(provider, registered.Data!.Cookie.Token);

        // Assert
        Assert.Equal(200, response.StatusCode);
        Assert.Equal(Email, response.Data!.Body.User.Email);
        Assert.Equal(_clock.Now + SessionRules.IdleLifetime, response.Data.Cookie.ExpiresAt);
        var session = Assert.Single(await ReadSessionsAsync());
        Assert.Equal(_clock.Now, session.LastUsedAt);
        var valid = Assert.Single(session.Tokens, t => t.ExchangedAt is null);
        Assert.Equal(RefreshTokenSecret.HashOf(response.Data.Cookie.Token), valid.TokenHash);
    }

    [Fact]
    public async Task Token_trocado_da_409_e_depois_de_10_segundos_a_revogacao_fica_gravada()
    {
        // Arrange
        var provider = BuildProvider(registrationEnabled: true);
        var first = (await RegisterAsync(provider)).Data!.Cookie.Token;
        var second = (await RefreshAsync(provider, first)).Data!.Cookie.Token;

        // Act
        _clock.Now = Start + SessionRules.ReuseGracePeriod;
        var justExchanged = await RefreshAsync(provider, first);
        _clock.Now += TimeSpan.FromMicroseconds(1);
        var reused = await RefreshAsync(provider, first);

        // Assert
        Assert.Equal(409, justExchanged.StatusCode);
        Assert.Equal(401, reused.StatusCode);
        Assert.Equal(_clock.Now, Assert.Single(await ReadSessionsAsync()).RevokedAt);
        Assert.Equal(401, (await RefreshAsync(provider, second)).StatusCode);
    }

    [Fact]
    public async Task Saida_grava_a_revogacao_e_o_token_deixa_de_renovar()
    {
        // Arrange
        var provider = BuildProvider(registrationEnabled: true);
        var token = (await RegisterAsync(provider)).Data!.Cookie.Token;

        // Act
        ApiResponse<object> response;
        await using (var scope = provider.CreateAsyncScope())
        {
            response = await scope.ServiceProvider.GetRequiredService<ILogoutUseCase>().ExecuteAsync(token);
        }

        // Assert
        Assert.Equal(204, response.StatusCode);
        Assert.Equal(Start, Assert.Single(await ReadSessionsAsync()).RevokedAt);
        Assert.Equal(401, (await RefreshAsync(provider, token)).StatusCode);
    }

    // RN-23

    [Fact]
    public async Task Senha_trocada_no_meio_da_conferencia_responde_401_sem_abrir_nem_encerrar_sessao()
    {
        // Arrange
        var provider = BuildProvider(registrationEnabled: true);
        var registered = await RegisterAsync(provider);
        var token = registered.Data!.Cookie.Token;
        _duringVerification = ChangePasswordFromOutside;
        _logs.Messages.Clear();

        // Act
        var response = await LoginAsync(provider, token);

        // Assert
        Assert.Equal(401, response.StatusCode);
        Assert.Equal(LoginUseCase.RefusedMessage, response.Message);
        Assert.Null(response.Data);
        Assert.Null(Assert.Single(await ReadSessionsAsync()).RevokedAt);
        Assert.Contains(
            $"Login recusado: a senha da conta {registered.Data.Body.User.Id} mudou durante a entrada.",
            _logs.Messages);
        Assert.DoesNotContain(_logs.Messages, message => message.Contains("Login certo"));
        Assert.Equal(200, (await RefreshAsync(provider, token)).StatusCode);
    }

    [Fact]
    public async Task Login_com_a_confirmacao_da_sessao_perdida_responde_200_e_abre_uma_so()
    {
        // Arrange
        var provider = BuildProvider(registrationEnabled: true);
        var registered = await RegisterAsync(provider);
        _commit.LoseNextReply = true;

        // Act
        var response = await LoginAsync(provider, registered.Data!.Cookie.Token);

        // Assert
        Assert.Equal(200, response.StatusCode);
        var sessions = await ReadSessionsAsync();
        Assert.Equal(2, sessions.Count);
        Assert.Single(sessions, session => session.RevokedAt is null);
        Assert.Equal(200, (await RefreshAsync(provider, response.Data!.Cookie.Token)).StatusCode);
    }

    // RN-21 e RN-23: a composição da troca de senha e da saída de todos.

    [Fact]
    public async Task Troca_de_senha_grava_a_senha_nova_e_encerra_as_sessoes_dos_outros_aparelhos()
    {
        // Arrange
        var provider = BuildProvider(registrationEnabled: true);
        var mine = (await RegisterAsync(provider)).Data!.Cookie.Token;
        var other = (await LoginAsync(provider, null)).Data!.Cookie.Token;
        _clock.Now = Start + TimeSpan.FromHours(1);

        // Act
        var response = await ChangePasswordAsync(provider, Password, mine);

        // Assert
        Assert.Equal(200, response.StatusCode);
        Assert.Equal(Email, response.Data!.Body.User.Email);
        Assert.Equal(401, (await RefreshAsync(provider, other)).StatusCode);
        Assert.Equal(200, (await RefreshAsync(provider, response.Data.Cookie.Token)).StatusCode);
        Assert.Equal(401, (await LoginAsync(provider, null)).StatusCode);
        Assert.Equal(200, (await LoginAsync(provider, null, NewPassword)).StatusCode);
    }

    // D-18: o mesmo trabalho para a senha certa e a errada, também quando a gravação recusa as duas.
    [Theory]
    [InlineData("nenhuma", 400, 200)]
    [InlineData("pausa gravada durante o hash", 429, 429)]
    [InlineData("token renovado durante o hash", 409, 409)]
    public async Task Troca_faz_uma_conferencia_e_um_calculo_de_hash_com_a_senha_certa_e_a_errada(
        string interference, int wrongStatus, int rightStatus)
    {
        // Arrange
        var provider = BuildProvider(registrationEnabled: true);
        await RegisterAsync(provider);
        var answers = new List<(int Status, string? Message, string Fields, TimeSpan? RetryAfter)>();
        var work = new List<(int Verifications, int Hashes)>();

        // Act
        // A errada primeiro: a certa, sem interferência, troca a senha.
        foreach (var current in new[] { WrongPassword, Password })
        {
            _duringVerification = null;
            var token = (await LoginAsync(provider, null)).Data!.Cookie.Token;
            _duringVerification = interference switch
            {
                "pausa gravada durante o hash" => PauseEverySession,
                "token renovado durante o hash" => () => RenewFromAnotherTab(provider, token),
                _ => null
            };
            (_verifications, _hashes) = (0, 0);

            var response = await ChangePasswordAsync(provider, current, token);

            work.Add((_verifications, _hashes));
            answers.Add(
                (response.StatusCode, response.Message, string.Join(",", response.Fields), response.RetryAfter));
        }

        // Assert
        Assert.Equal([(1, 1), (1, 1)], work);
        Assert.Equal((wrongStatus, rightStatus), (answers[0].Status, answers[1].Status));
        if (wrongStatus == rightStatus)
        {
            Assert.Equal(answers[0], answers[1]);
        }
    }

    [Theory]
    [InlineData(Password)]
    [InlineData(WrongPassword)]
    public async Task Senha_mudada_por_fora_durante_a_conferencia_responde_409_sem_contar_erro_nem_gravar(
        string current)
    {
        // Arrange
        var provider = BuildProvider(registrationEnabled: true);
        var token = (await RegisterAsync(provider)).Data!.Cookie.Token;
        _duringVerification = ChangePasswordFromOutside;

        // Act
        var response = await ChangePasswordAsync(provider, current, token);

        // Assert
        Assert.Equal(409, response.StatusCode);
        Assert.Equal(ChangePasswordUseCase.CredentialChangedMessage, response.Message);
        var session = Assert.Single(await ReadSessionsAsync());
        Assert.Equal(0, session.PasswordFailures);
        Assert.Null(session.RevokedAt);
        Assert.Null(Assert.Single(session.Tokens).ExchangedAt);
        Assert.Equal("hash-de-outra-senha", (await NewContext().Users.SingleAsync(CancellationToken)).PasswordHash);
    }

    [Theory]
    [InlineData("PESSOA@example.com", 403)]
    [InlineData(null, 200)]
    public async Task So_o_e_mail_de_demonstracao_informado_na_composicao_nao_troca_a_senha(
        string? demoEmail, int status)
    {
        // Arrange
        var provider = BuildProvider(registrationEnabled: true, demoEmail);
        var token = (await RegisterAsync(provider)).Data!.Cookie.Token;

        // Act
        var response = await ChangePasswordAsync(provider, Password, token);

        // Assert
        Assert.Equal(status, response.StatusCode);
    }

    // RN-24

    [Fact]
    public async Task Sair_de_todos_encerra_no_banco_todas_as_sessoes_da_conta()
    {
        // Arrange
        var provider = BuildProvider(registrationEnabled: true);
        var mine = (await RegisterAsync(provider)).Data!.Cookie.Token;
        var other = (await LoginAsync(provider, null)).Data!.Cookie.Token;
        _clock.Now = Start + TimeSpan.FromHours(1);

        // Act
        ApiResponse<object> response;
        await using (var scope = provider.CreateAsyncScope())
        {
            response = await scope.ServiceProvider.GetRequiredService<ILogoutAllUseCase>().ExecuteAsync(mine);
        }

        // Assert
        Assert.Equal(204, response.StatusCode);
        Assert.Equal(
            [(DateTimeOffset?)_clock.Now, _clock.Now], (await ReadSessionsAsync()).Select(s => s.RevokedAt));
        Assert.Equal(401, (await RefreshAsync(provider, mine)).StatusCode);
        Assert.Equal(401, (await RefreshAsync(provider, other)).StatusCode);
    }

    public override void Dispose()
    {
        foreach (var provider in _providers)
        {
            provider.Dispose();
        }

        Directory.Delete(_keyFolder, recursive: true);
        base.Dispose();
    }

    // A composição do Program.cs, com o relógio do teste e uma chave criada na hora.
    private ServiceProvider BuildProvider(bool? registrationEnabled = null, string? demoEmail = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(_logs));
        services.AddSingleton<TimeProvider>(_clock);

        var commonPasswords = CommonPasswords.Load();
        EmailAddress.TryCreate(demoEmail, out var demo);
        if (registrationEnabled is { } enabled)
        {
            services.AddApplication(commonPasswords, enabled, demo);
        }
        else
        {
            services.AddApplication(commonPasswords, demoAccountEmail: demo);
        }

        services.AddInfrastructure(ConnectionString);
        services.AddScoped<IPasswordHasher<AuthUser>>(scoped => new PasswordHasherStub(
            new PasswordHasher<AuthUser>(scoped.GetRequiredService<IOptions<PasswordHasherOptions>>()),
            () =>
            {
                _verifications++;
                _duringVerification?.Invoke();
            },
            () => _hashes++));
        services.ConfigureDbContext<AuthDbContext>(options => options.AddInterceptors(_commit));
        services.AddAccessTokens(
            Path.Combine(_keyFolder, "signing.pem"), true, new AccessTokenOptions("rende-auth", "rende-api"));

        var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        _providers.Add(provider);

        return provider;
    }

    private static async Task<ApiResponse<AuthResult>> RegisterAsync(ServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IRegisterUseCase>()
            .ExecuteAsync(new RegisterRequest(Email, Password), null);
    }

    private static async Task<ApiResponse<AuthResult>> LoginAsync(
        ServiceProvider provider, string? refreshToken, string password = Password)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ILoginUseCase>()
            .ExecuteAsync(new LoginRequest(Email, password), refreshToken);
    }

    private static async Task<ApiResponse<AuthResult>> ChangePasswordAsync(
        ServiceProvider provider, string currentPassword, string refreshToken)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IChangePasswordUseCase>()
            .ExecuteAsync(new ChangePasswordRequest(currentPassword, NewPassword), refreshToken);
    }

    private static async Task<ApiResponse<AuthResult>> RefreshAsync(ServiceProvider provider, string refreshToken)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IRefreshUseCase>().ExecuteAsync(refreshToken);
    }

    private static async Task<ApiResponse<object>> EnsureDemoUserAsync(ServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IEnsureDemoUserUseCase>()
            .ExecuteAsync(Email, Password);
    }

    // Da mais antiga para a mais nova.
    private async Task<List<Session>> ReadSessionsAsync() =>
        await NewContext().Sessions.Include(s => s.Tokens).OrderBy(s => s.StartedAt).ToListAsync(CancellationToken);

    // Síncrono, para rodar de dentro do dublê do hasher, por outra conexão.
    private void ChangePasswordFromOutside()
    {
        using var connection = new NpgsqlConnection(ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(
            """UPDATE "USERS" SET "PASSWORD_HASH" = 'hash-de-outra-senha', "SECURITY_STAMP" = 'carimbo-novo'""",
            connection);
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    // Síncrono pelo mesmo motivo da mudança por fora.
    private void PauseEverySession()
    {
        using var connection = new NpgsqlConnection(ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand("""UPDATE "SESSIONS" SET "PASSWORD_PAUSED_UNTIL" = @until""", connection);
        command.Parameters.AddWithValue("until", _clock.Now + SessionRules.PasswordPause);
        Assert.True(command.ExecuteNonQuery() > 0);
    }

    // No pool de threads, para o bloqueio não prender o contexto de sincronização do xUnit.
    private static void RenewFromAnotherTab(ServiceProvider provider, string token) =>
        Assert.Equal(200, Task.Run(() => RefreshAsync(provider, token)).GetAwaiter().GetResult().StatusCode);

    // Exceção à regra de não dublar o Identity, autorizada na spec: delega ao hasher real.
    private sealed class PasswordHasherStub(
        IPasswordHasher<AuthUser> real, Action duringVerification, Action onHashing) : IPasswordHasher<AuthUser>
    {
        public string HashPassword(AuthUser user, string password)
        {
            onHashing();
            return real.HashPassword(user, password);
        }

        public PasswordVerificationResult VerifyHashedPassword(
            AuthUser user, string hashedPassword, string providedPassword)
        {
            var result = real.VerifyHashedPassword(user, hashedPassword, providedPassword);
            duringVerification();
            return result;
        }
    }

    // O banco confirma e a resposta não chega.
    private sealed class LostCommitStub : DbTransactionInterceptor
    {
        public bool LoseNextReply { get; set; }

        public override Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (!LoseNextReply)
            {
                return Task.CompletedTask;
            }

            LoseNextReply = false;
            throw new NpgsqlException("falha do teste", new EndOfStreamException());
        }
    }

    private sealed class LoggerProviderStub : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Enqueue(formatter(state, exception));

        public void Dispose()
        {
        }
    }

    private sealed class TimeProviderStub(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
