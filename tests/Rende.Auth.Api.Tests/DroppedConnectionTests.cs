using System.Data.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Rende.Auth.Infrastructure.Identity;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// Depois de o banco reiniciar, o pool ainda guarda as conexões que o servidor encerrou. O primeiro pedido não pode
// pagar por isso com um 500.
public sealed class DroppedConnectionTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    private const int PooledConnections = 8;

    [Fact]
    public async Task Renovacao_como_primeiro_pedido_depois_da_queda_responde_200()
    {
        // Arrange
        var token = await OpenSessionAsync();
        await DropPooledConnectionsAsync();

        // Act
        var response = await RefreshAsync(token);

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
        Assert.NotEqual(token, TokenFrom(response));
    }

    [Fact]
    public async Task Saida_como_primeiro_pedido_depois_da_queda_responde_204_e_encerra_a_sessao()
    {
        // Arrange
        var token = await OpenSessionAsync();
        await DropPooledConnectionsAsync();

        // Act
        var response = await LogoutAsync(token);

        // Assert
        Assert.Equal(204, (int)response.StatusCode);
        Assert.NotNull(Assert.Single(await ReadSessionsAsync()).RevokedAt);
    }

    [Fact]
    public async Task Cadastro_como_primeiro_pedido_depois_da_queda_responde_201()
    {
        // Arrange
        _ = Client;
        await DropPooledConnectionsAsync();

        // Act
        var response = await RegisterAsync();

        // Assert
        Assert.Equal(201, (int)response.StatusCode);
        Assert.Equal(1, await CountAccountsAsync());
        Assert.Single(await ReadSessionsAsync());
    }

    // A queda antes da busca repete só a busca; a queda durante a conferência, só a gravação. O hash, nunca (RN-04).
    [Theory]
    [InlineData("antes do pedido", Password, 200)]
    [InlineData("antes do pedido", WrongPassword, 401)]
    [InlineData("durante a conferencia", Password, 200)]
    [InlineData("durante a conferencia", WrongPassword, 401)]
    public async Task Login_depois_da_queda_responde_sem_erro_e_confere_o_hash_uma_vez_so(
        string moment, string password, int status)
    {
        // Arrange
        var hasher = new HasherProbe();
        ConfigureServices = services => services.AddScoped<IPasswordHasher<AuthUser>>(provider =>
            new PasswordHasherStub(
                new PasswordHasher<AuthUser>(provider.GetRequiredService<IOptions<PasswordHasherOptions>>()), hasher));
        await CreateAccountAsync();
        await WarmPoolAsync();
        if (moment == "antes do pedido")
        {
            DropConnections();
        }
        else
        {
            hasher.DuringVerification = DropConnections;
        }

        // Act
        var response = await LoginAsync(password: password);

        // Assert
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(1, hasher.Verifications);
        var failures = await UseDatabaseAsync(context =>
            context.Users.Select(user => user.AccessFailedCount).SingleAsync(CancellationToken));
        Assert.Equal(status == 401 ? 1 : 0, failures);
    }

    [Fact]
    public async Task Renovacoes_juntas_depois_da_queda_nao_respondem_500()
    {
        // Arrange
        var tokens = new List<string> { await OpenSessionAsync() };
        for (var index = 0; index < 3; index++)
        {
            tokens.Add(TokenFrom(await LoginAsync()));
        }

        await DropPooledConnectionsAsync();

        // Act
        var responses = await Task.WhenAll(tokens.Select(token => RefreshAsync(token)));

        // Assert
        Assert.Equal([200, 200, 200, 200], responses.Select(response => (int)response.StatusCode));
    }

    // A troca foi gravada e a confirmação se perdeu: a repetição encontra o token já trocado (RN-10).
    [Fact]
    public async Task Troca_com_a_confirmacao_perdida_responde_409_e_a_sessao_continua()
    {
        // Arrange
        var commit = UseLostCommit();
        var token = await OpenSessionAsync();
        commit.LoseNext();

        // Act
        var response = await RefreshAsync(token);

        // Assert
        await AssertRefusalAsync(
            response, 409, "Sua sessão acabou de ser renovada em outra aba. Tente de novo.");
        Assert.Empty(SetCookies(response));
        var session = Assert.Single(await ReadSessionsAsync());
        Assert.Null(session.RevokedAt);
        Assert.Equal(2, session.Tokens.Count);
        Assert.Single(session.Tokens, stored => stored.ExchangedAt is null);
    }

    [Fact]
    public async Task Saida_com_a_confirmacao_perdida_responde_204_e_a_sessao_fica_encerrada()
    {
        // Arrange
        var commit = UseLostCommit();
        var token = await OpenSessionAsync();
        commit.LoseNext();

        // Act
        var response = await LogoutAsync(token);

        // Assert
        Assert.Equal(204, (int)response.StatusCode);
        Assert.Equal(Start, Assert.Single(await ReadSessionsAsync()).RevokedAt);
    }

    private LostCommitStub UseLostCommit()
    {
        var commit = new LostCommitStub();
        ConfigureServices = services =>
            services.ConfigureDbContext<AuthDbContext>(options => options.AddInterceptors(commit));

        return commit;
    }

    private void DropConnections() => Assert.True(PostgreSqlFixture.DropConnections(ConnectionString) > 0);

    // Várias conexões mortas no pool: um pedido que só trocasse de conexão pegaria outra morta.
    private async Task DropPooledConnectionsAsync()
    {
        await WarmPoolAsync();
        Assert.True(PostgreSqlFixture.DropConnections(ConnectionString) >= PooledConnections);
    }

    // Abre várias ao mesmo tempo pelo contexto do serviço, para todas voltarem ao pool dele.
    private async Task WarmPoolAsync()
    {
        var scopes = Enumerable.Range(0, PooledConnections).Select(_ => Factory.Services.CreateAsyncScope()).ToList();
        foreach (var scope in scopes)
        {
            await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database
                .OpenConnectionAsync(CancellationToken);
        }

        foreach (var scope in scopes)
        {
            await scope.DisposeAsync();
        }
    }

    private sealed class HasherProbe
    {
        private int _verifications;

        public Action? DuringVerification { get; set; }

        public int Verifications => _verifications;

        public void Verifying()
        {
            Interlocked.Increment(ref _verifications);
            DuringVerification?.Invoke();
        }
    }

    // A exceção autorizada ao dublê do Identity: chama o hasher real e só observa.
    private sealed class PasswordHasherStub(IPasswordHasher<AuthUser> real, HasherProbe probe)
        : IPasswordHasher<AuthUser>
    {
        public string HashPassword(AuthUser user, string password) => real.HashPassword(user, password);

        public PasswordVerificationResult VerifyHashedPassword(
            AuthUser user, string hashedPassword, string providedPassword)
        {
            probe.Verifying();
            return real.VerifyHashedPassword(user, hashedPassword, providedPassword);
        }
    }

    // O banco confirma e a resposta não chega: o mesmo erro de uma conexão que cai na hora.
    private sealed class LostCommitStub : DbTransactionInterceptor
    {
        private int _lose;

        public void LoseNext() => _lose = 1;

        public override Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) =>
            Interlocked.Exchange(ref _lose, 0) == 1
                ? throw new NpgsqlException("A resposta se perdeu.", new EndOfStreamException())
                : Task.CompletedTask;
    }
}
