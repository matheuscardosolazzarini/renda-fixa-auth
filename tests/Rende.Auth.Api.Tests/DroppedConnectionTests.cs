using System.Data.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Rende.Auth.Application.Sessions;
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

    // RN-23 (D-19): a consulta confirma primeiro. A confirmação que se perde é a da gravação, a segunda.
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a segunda queda é na trava da conta, na repetição
    public async Task Troca_de_senha_com_a_confirmacao_da_gravacao_perdida_responde_200_com_o_unico_token_valido(
        bool dropsTwice)
    {
        // Arrange
        var commit = new LostCommitStub();
        var accountLock = new AccountLockDropStub();
        ConfigureServices = services => services.ConfigureDbContext<AuthDbContext>(
            options => options.AddInterceptors(commit, accountLock));
        var token = await OpenSessionAsync();
        await LoginAsync();
        var oldHash = await ReadPasswordHashAsync();
        string? hashWhenLost = null;
        commit.LoseAfter(2, async () =>
        {
            hashWhenLost = await ReadPasswordHashAsync();
            accountLock.DropNext = dropsTwice;
        });

        // Act
        var response = await ChangePasswordAsync(token);

        // Assert: a senha nova já estava no banco quando a resposta da gravação se perdeu.
        Assert.NotNull(hashWhenLost);
        Assert.NotEqual(oldHash, hashWhenLost);
        Assert.False(accountLock.DropNext);
        Assert.Equal(200, (int)response.StatusCode);
        var next = TokenFrom(response);
        var kept = Assert.Single(await ReadSessionsAsync(), session => session.RevokedAt is null);
        Assert.Equal(2, kept.Tokens.Count);
        Assert.Equal(
            RefreshTokenSecret.HashOf(next),
            Assert.Single(kept.Tokens, stored => stored.ExchangedAt is null).TokenHash);
        Assert.Single(Logs.Entries, entry =>
            entry.Message.EndsWith("Outras sessões encerradas: 1.", StringComparison.Ordinal));
        // Um pedido novo com o cookie antigo, e a senha que já não é a atual: nada é contado.
        await AssertRefusalAsync(await ChangePasswordAsync(token), 409, JustExchangedMessage);
        Assert.All(await ReadSessionsAsync(), session => Assert.Equal(0, session.PasswordFailures));
        Assert.Equal(200, (int)(await RefreshAsync(next)).StatusCode);
    }

    private Task<string?> ReadPasswordHashAsync() =>
        UseDatabaseAsync(context => context.Users.Select(user => user.PasswordHash).SingleAsync(CancellationToken));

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
        private int _commitsLeft;
        private Func<Task>? _beforeLoss;

        public void LoseNext() => _commitsLeft = 1;

        // Perde a resposta do commit de número commit, contado a partir daqui, depois de rodar beforeLoss.
        public void LoseAfter(int commit, Func<Task> beforeLoss)
        {
            _beforeLoss = beforeLoss;
            _commitsLeft = commit;
        }

        public override async Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (_commitsLeft == 0 || --_commitsLeft != 0)
            {
                return;
            }

            if (_beforeLoss is { } beforeLoss)
            {
                await beforeLoss();
            }

            throw Lost();
        }

        public static NpgsqlException Lost() => new("A resposta se perdeu.", new EndOfStreamException());
    }

    private sealed class AccountLockDropStub : DbCommandInterceptor
    {
        public bool DropNext { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (DropNext && command.CommandText.Contains("FROM \"USERS\"")
                && command.CommandText.Contains("FOR UPDATE"))
            {
                DropNext = false;
                throw LostCommitStub.Lost();
            }

            return ValueTask.FromResult(result);
        }
    }
}
