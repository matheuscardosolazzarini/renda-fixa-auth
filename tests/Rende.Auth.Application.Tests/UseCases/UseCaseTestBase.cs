using Microsoft.Extensions.Logging;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.Passwords;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Application.Tokens;
using Rende.Auth.Application.UseCases;
using Rende.Auth.Domain.Entities;

namespace Rende.Auth.Application.Tests.UseCases;

// Dublês comuns aos casos de uso. A sessão é sempre a Session real do domínio: o dublê só guarda e procura.
public abstract class UseCaseTestBase
{
    protected const string Email = "Pessoa@Example.com";
    protected const string Password = "cavalo bateria grampo azul";
    protected const string WrongPassword = "cavalo bateria grampo rosa";

    // Uma senha da lista de senhas comuns.
    protected const string ListedPassword = "iloveyouiloveyou";

    protected static readonly DateTimeOffset Start = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);

    // Diferente dos 15 minutos de verdade: o expiresAt da resposta tem de vir do token, e não de uma conta própria.
    protected static readonly TimeSpan AccessTokenLifetime = TimeSpan.FromMinutes(13);

    private static readonly PasswordRules Rules = new(CommonPasswords.Load());

    protected UseCaseTestBase()
    {
        Accounts = new AccountServiceStub(Journal);
        Sessions = new SessionRepositoryStub(Journal, Accounts);
        Tokens = new AccessTokenIssuerStub(Clock);
    }

    // A ordem das chamadas às interfaces.
    protected List<string> Journal { get; } = [];

    private protected List<LogEntry> Logs { get; } = [];

    private protected TimeProviderStub Clock { get; } = new(Start);

    private protected AccountServiceStub Accounts { get; }

    private protected SessionRepositoryStub Sessions { get; }

    private protected AccessTokenIssuerStub Tokens { get; }

    protected RegisterUseCase Register(bool enabled = true) =>
        new(new RegistrationOptions(enabled), Accounts, Rules, Opener(), new LoggerStub<RegisterUseCase>(Logs));

    protected LoginUseCase Login() => new(Accounts, Opener(), new LoggerStub<LoginUseCase>(Logs));

    private protected RefreshUseCase Refresh() =>
        new(Sessions, Accounts, Tokens, Clock, new LoggerStub<RefreshUseCase>(Logs));

    private protected LogoutUseCase Logout() => new(Sessions, Clock, new LoggerStub<LogoutUseCase>(Logs));

    // Sem e-mail informado, nenhuma conta é de demonstração.
    private protected ChangePasswordUseCase ChangePassword(string? demoEmail = null)
    {
        EmailAddress.TryCreate(demoEmail, out var demo);

        return new(Sessions, Accounts, Rules, new DemoAccountOptions(demo), Tokens, Clock,
            new LoggerStub<ChangePasswordUseCase>(Logs));
    }

    private protected LogoutAllUseCase LogoutAll() => new(Sessions, Clock, new LoggerStub<LogoutAllUseCase>(Logs));

    protected EnsureDemoUserUseCase EnsureDemoUser() =>
        new(Accounts, Rules, new LoggerStub<EnsureDemoUserUseCase>(Logs));

    private SessionOpener Opener() => new(Sessions, Tokens, Clock);

    // Uma sessão já aberta, como a que o cookie recebido apontaria. Devolve também o token em claro.
    protected (Session Session, string Token) SeedSession(Guid userId)
    {
        var secret = RefreshTokenSecret.Generate();
        var session = Session.Start(userId, secret.Hash, Clock.Now);
        Sessions.All.Add(session);

        return (session, secret.Value);
    }

    // Troca o token direto no domínio, para montar o cenário sem passar pelo caso de uso.
    protected string ExchangeNow(Session session, string token)
    {
        var next = RefreshTokenSecret.Generate();
        session.Exchange(RefreshTokenSecret.HashOf(token), next.Hash, Clock.Now);

        return next.Value;
    }

    protected static void AssertDoesNotContain(string text, params string[] secrets)
    {
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private protected sealed record LogEntry(LogLevel Level, string Message, string Text);

    private protected sealed class LoggerStub<T>(List<LogEntry> entries) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, exception);
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? string.Join(" ", pairs.Select(pair => $"{pair.Key}={pair.Value}"))
                : $"{state}";

            entries.Add(new LogEntry(logLevel, message, $"{message} {values} {exception}"));
        }
    }

    private protected sealed class TimeProviderStub(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private protected sealed class AccountServiceStub(List<string> journal) : IAccountService
    {
        public List<(Account Account, string Password)> All { get; } = [];

        // O que acontece enquanto a senha atual é conferida, fora de qualquer trava.
        public Action? WhileCheckingThePassword { get; set; }

        // Faz o papel da senha apagada entre a consulta da conta e a conferência.
        public bool PasswordIsGoneAtTheCheck { get; set; }

        public Account Add(string email, string password, bool hasPassword = true)
        {
            var account = new Account(Guid.NewGuid(), email, hasPassword, $"carimbo-{Guid.NewGuid():N}");
            All.Add((account, password));

            return account;
        }

        public Task<Account?> CreateAsync(EmailAddress email, string password)
        {
            journal.Add("accounts.Create");

            return Task.FromResult(Find(email) is null ? Add(email.Value, password) : null);
        }

        public Task<Account?> AuthenticateAsync(EmailAddress email, string password)
        {
            journal.Add("accounts.Authenticate");

            var account = Find(email);

            return Task.FromResult(account is not null && All.Any(a => a.Account == account && a.Password == password)
                ? account
                : null);
        }

        public Task<Account?> FindAsync(Guid id)
        {
            journal.Add("accounts.Find");

            return Task.FromResult(All.Select(a => a.Account).SingleOrDefault(a => a.Id == id));
        }

        public Task<PasswordCheck?> CheckPasswordAsync(Guid accountId, string password)
        {
            journal.Add("accounts.CheckPassword");

            var entry = All.SingleOrDefault(a => a.Account.Id == accountId);
            var check = entry.Account is { HasPassword: true } && !PasswordIsGoneAtTheCheck
                ? new PasswordCheck(entry.Password == password, entry.Account.CredentialStamp)
                : null;

            // Depois da leitura: o que acontecer aqui não entra no carimbo devolvido.
            WhileCheckingThePassword?.Invoke();

            return Task.FromResult(check);
        }

        public PasswordHash HashPassword(string password)
        {
            journal.Add("accounts.HashPassword");

            return new PasswordHash(HashOf(password));
        }

        public static string HashOf(string password) => $"hash de {password}";

        public string? StampOf(Guid accountId) =>
            All.Select(a => a.Account).SingleOrDefault(a => a.Id == accountId)?.CredentialStamp;

        // Uma mudança de credencial feita por fora do pedido.
        public void ChangeStamp(Guid accountId)
        {
            var index = All.FindIndex(a => a.Account.Id == accountId);
            var (account, password) = All[index];

            All[index] = (account with { CredentialStamp = $"carimbo-{Guid.NewGuid():N}" }, password);
        }

        private Account? Find(EmailAddress email) =>
            All.Select(a => a.Account)
                .SingleOrDefault(a => string.Equals(a.Email, email.Value, StringComparison.OrdinalIgnoreCase));
    }

    private protected sealed class SessionRepositoryStub(List<string> journal, AccountServiceStub accounts)
        : ISessionRepository
    {
        public List<Session> All { get; } = [];

        // O que acontece enquanto a chamada espera a trava da conta, antes de a mudança rodar.
        public Action? WhileWaitingForTheAccountLock { get; set; }

        // A mudança roda e a gravação falha.
        public bool FailsToSave { get; set; }

        // A senha nova pedida pela última mudança gravada.
        public PasswordHash? SavedPassword { get; private set; }

        // O que acontece enquanto a chamada espera a trava da linha, antes de a mudança rodar.
        public Action? WhileWaitingForTheLock { get; set; }

        // Faz o papel da credencial que mudou entre a conferência e a gravação: nada é gravado.
        public bool RefusesToOpen { get; set; }

        public List<string?> ReceivedStamps { get; } = [];

        public Task<bool> AddAsync(Session session, string? credentialStamp)
        {
            journal.Add("sessions.Add");
            ReceivedStamps.Add(credentialStamp);

            if (!RefusesToOpen)
            {
                All.Add(session);
            }

            return Task.FromResult(!RefusesToOpen);
        }

        public Task<TResult?> ChangeByTokenAsync<TResult>(byte[] tokenHash, Func<Session, TResult> change)
            where TResult : class
        {
            journal.Add("sessions.Change");

            var session = All.SingleOrDefault(s => s.Tokens.Any(t => t.TokenHash.SequenceEqual(tokenHash)));

            if (session is null)
            {
                return Task.FromResult<TResult?>(null);
            }

            WhileWaitingForTheLock?.Invoke();

            return Task.FromResult<TResult?>(change(session));
        }

        public Task<AccountChange<TResult>?> ChangeWithAccountAsync<TResult>(
            byte[] tokenHash, Func<Session, LockedAccount, TResult> change)
            where TResult : class
        {
            journal.Add("sessions.ChangeWithAccount");

            var session = All.SingleOrDefault(s => s.Tokens.Any(t => t.TokenHash.SequenceEqual(tokenHash)));

            if (session is null)
            {
                return Task.FromResult<AccountChange<TResult>?>(null);
            }

            WhileWaitingForTheAccountLock?.Invoke();

            var account = new LockedAccount(accounts.StampOf(session.UserId));
            var result = change(session, account);

            if (FailsToSave)
            {
                throw new InvalidOperationException("falha do teste ao gravar");
            }

            SavedPassword = account.NewPassword ?? SavedPassword;

            var ended = 0;
            if (account.OtherSessionsEndedAt is { } endedAt)
            {
                foreach (var other in All.Where(s => s.UserId == session.UserId && s != session && s.RevokedAt is null))
                {
                    ended += endedAt < other.ExpiresAt ? 1 : 0;
                    other.Revoke(endedAt);
                }
            }

            return Task.FromResult<AccountChange<TResult>?>(new AccountChange<TResult>(result, ended));
        }
    }

    private protected sealed class AccessTokenIssuerStub(TimeProvider clock) : IAccessTokenIssuer
    {
        private int _issued;

        public AccessToken Issue(Guid userId) =>
            new($"acesso-{++_issued}-{userId}", clock.GetUtcNow() + AccessTokenLifetime);
    }
}
