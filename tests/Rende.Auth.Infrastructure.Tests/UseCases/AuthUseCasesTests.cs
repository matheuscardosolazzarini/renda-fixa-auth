using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rende.Auth.Application;
using Rende.Auth.Application.Common;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.Passwords;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Application.UseCases;
using Rende.Auth.Domain.Entities;
using Rende.Auth.Domain.ValueObjects;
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

    private static readonly DateTimeOffset Start = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly TimeProviderStub _clock = new(Start);
    private readonly string _keyFolder = Directory.CreateTempSubdirectory("rende-auth-key-").FullName;
    private readonly List<ServiceProvider> _providers = [];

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
    private ServiceProvider BuildProvider(bool? registrationEnabled = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(_clock);

        var commonPasswords = CommonPasswords.Load();
        if (registrationEnabled is { } enabled)
        {
            services.AddApplication(commonPasswords, enabled);
        }
        else
        {
            services.AddApplication(commonPasswords);
        }

        services.AddInfrastructure(ConnectionString);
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

    private static async Task<ApiResponse<AuthResult>> LoginAsync(ServiceProvider provider, string? refreshToken)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ILoginUseCase>()
            .ExecuteAsync(new LoginRequest(Email, Password), refreshToken);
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

    private sealed class TimeProviderStub(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
