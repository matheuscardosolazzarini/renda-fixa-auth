using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Rende.Auth.Application.Accounts;

namespace Rende.Auth.Infrastructure.Identity;

public sealed class IdentityAccountService(
    AuthDbContext context,
    UserManager<AuthUser> userManager,
    IPasswordHasher<AuthUser> passwordHasher,
    DummyPasswordHash dummyHash,
    TimeProvider timeProvider,
    ILogger<IdentityAccountService> logger) : IAccountService
{
    // Padrão do Identity (LockoutOptions). O prazo curto limita o estrago de quem erra de propósito para trancar a
    // conta de outra pessoa (OWASP Authentication).
    private const int MaxFailedAttempts = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(5);

    public async Task<Account?> CreateAsync(EmailAddress email, string password)
    {
        var user = new AuthUser { UserName = email.Value, Email = email.Value };

        try
        {
            var result = await userManager.CreateAsync(user, password);

            if (result.Succeeded)
            {
                return new Account(user.Id, email.Value, HasPassword: true, user.SecurityStamp);
            }

            if (result.Errors.All(IsDuplicate))
            {
                return null;
            }

            // Só os códigos: a descrição do Identity repete o e-mail.
            throw new InvalidOperationException(
                $"O Identity recusou criar a conta: {string.Join(", ", result.Errors.Select(e => e.Code))}.");
        }
        catch (DbUpdateException exception) when (IsDuplicate(exception))
        {
            // Outro cadastro gravou o mesmo e-mail entre a checagem do Identity e esta gravação.
            return null;
        }
    }

    public async Task<Account?> AuthenticateAsync(EmailAddress email, string password)
    {
        // O hash e o SECURITY_STAMP saem desta mesma leitura: lido depois, o carimbo poderia ser o da senha nova, e a
        // sessão abriria com a antiga (RN-23).
        var normalizedEmail = userManager.NormalizeEmail(email.Value);
        var user = await context.Users.AsNoTracking()
            .SingleOrDefaultAsync(u => u.NormalizedEmail == normalizedEmail);

        // Confere sempre, contra o hash falso quando falta a conta ou a senha. O CheckPasswordAsync responderia sem
        // conferir nesses casos, e o tempo diria que não há conta (RN-04).
        var verification = passwordHasher.VerifyHashedPassword(
            user ?? new AuthUser(), user?.PasswordHash ?? dummyHash.Value, password);

        // Lida depois da conferência, que demora: o bloqueio é avaliado no momento da gravação.
        var now = timeProvider.GetUtcNow();

        // Daqui em diante, um comando de gravação e só um: outro a mais denunciaria o caso pelo tempo.
        if (user?.PasswordHash is not null && verification != PasswordVerificationResult.Failed)
        {
            if (await ClearFailuresAsync(user.Id, now))
            {
                return new Account(user.Id, user.Email!, HasPassword: true, user.SecurityStamp);
            }

            logger.LogInformation("Login recusado: a conta {UserId} está bloqueada.", user.Id);
            return null;
        }

        // Sem conta, roda com um id que nenhuma conta tem.
        var counted = await CountFailureAsync(user?.Id ?? Guid.Empty, now);
        LogRefusal(user, counted);

        return null;
    }

    public Task<Account?> FindAsync(Guid id) =>
        context.Users.AsNoTracking()
            .Where(u => u.Id == id)
            .Select(u => new Account(u.Id, u.Email!, u.PasswordHash != null, u.SecurityStamp))
            .SingleOrDefaultAsync();

    public async Task<PasswordCheck?> CheckPasswordAsync(Guid accountId, string password)
    {
        // Como no login, o hash e o SECURITY_STAMP saem desta mesma leitura (RN-23).
        var user = await context.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == accountId);

        if (user?.PasswordHash is null)
        {
            return null;
        }

        // Sem ClearFailuresAsync nem CountFailureAsync: o limite da troca é da sessão, e não da conta (RN-22).
        var verification = passwordHasher.VerifyHashedPassword(user, user.PasswordHash, password);

        return new PasswordCheck(verification != PasswordVerificationResult.Failed, user.SecurityStamp);
    }

    // O hasher do Identity não olha a conta recebida.
    public PasswordHash HashPassword(string password) =>
        new(passwordHasher.HashPassword(new AuthUser(), password));

    private static bool IsDuplicate(IdentityError error) =>
        error.Code is nameof(IdentityErrorDescriber.DuplicateEmail)
            or nameof(IdentityErrorDescriber.DuplicateUserName);

    // Só os dois índices que dizem "este e-mail já tem conta": outra violação é defeito e segue como exceção.
    private static bool IsDuplicate(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "IX_USERS_NORMALIZED_EMAIL" or "IX_USERS_NORMALIZED_USER_NAME",
        };

    // A condição barra a senha certa de uma conta bloqueada, inclusive a que chega junto com o quinto erro. Sem usar
    // o LOCKOUT_ENABLED: o bloqueio vale para toda conta.
    private async Task<bool> ClearFailuresAsync(Guid userId, DateTimeOffset now) =>
        await context.Users
            .Where(u => u.Id == userId && (u.LockoutEnd == null || u.LockoutEnd <= now))
            .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.AccessFailedCount, 0)) > 0;

    // Num comando só, para erros simultâneos não se perderem, como se perdem no AccessFailedAsync. O retorno diz o
    // que houve: nenhuma linha, a tentativa não contou; nulo, contou; data, bloqueou. Nos erros que não bloqueiam, o
    // nulo apaga o bloqueio já vencido, que senão pareceria um bloqueio novo.
    // Numa repetição depois de o banco gravar e a resposta se perder, a contagem pode somar um erro a mais: é o lado
    // seguro.
    private Task<List<DateTimeOffset?>> CountFailureAsync(Guid userId, DateTimeOffset now)
    {
        var lockoutEnd = now + LockoutDuration;

        return context.Database
            .SqlQuery<DateTimeOffset?>(
                $"""
                UPDATE "USERS"
                SET "ACCESS_FAILED_COUNT" =
                        CASE WHEN "ACCESS_FAILED_COUNT" + 1 >= {MaxFailedAttempts} THEN 0
                             ELSE "ACCESS_FAILED_COUNT" + 1 END,
                    "LOCKOUT_END" =
                        CASE WHEN "ACCESS_FAILED_COUNT" + 1 >= {MaxFailedAttempts} THEN {lockoutEnd}
                             ELSE NULL END
                WHERE "ID" = {userId} AND ("LOCKOUT_END" IS NULL OR "LOCKOUT_END" <= {now})
                RETURNING "LOCKOUT_END" AS "Value"
                """)
            .ToListAsync();
    }

    // O motivo sai aqui porque a interface só devolve null. Nunca o e-mail: há quem digite a senha nesse campo (RN-20).
    private void LogRefusal(AuthUser? user, List<DateTimeOffset?> counted)
    {
        if (user is null)
        {
            logger.LogInformation("Login recusado: não há conta com o e-mail informado.");
        }
        else if (counted.Count == 0)
        {
            logger.LogInformation("Login recusado: a conta {UserId} está bloqueada.", user.Id);
        }
        else if (user.PasswordHash is null)
        {
            logger.LogInformation("Login recusado: a conta {UserId} não tem senha.", user.Id);
        }
        else
        {
            logger.LogInformation("Login recusado: senha errada na conta {UserId}.", user.Id);
        }

        if (user is not null && counted is [not null])
        {
            logger.LogWarning(
                "Conta {UserId} bloqueada por {Minutes} minutos depois de {Attempts} erros seguidos.",
                user.Id, LockoutDuration.TotalMinutes, MaxFailedAttempts);
        }
    }
}
