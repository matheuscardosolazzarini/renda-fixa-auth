using Microsoft.Extensions.Logging;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Common;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.Passwords;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Application.Tokens;
using Rende.Auth.Domain.Entities;
using Rende.Auth.Domain.Enums;
using Rende.Auth.Domain.ValueObjects;

namespace Rende.Auth.Application.UseCases;

public interface IChangePasswordUseCase
{
    Task<ApiResponse<AuthResult>> ExecuteAsync(ChangePasswordRequest request, string? refreshToken);
}

public sealed class ChangePasswordUseCase(
    ISessionRepository sessions,
    IAccountService accounts,
    PasswordRules passwordRules,
    DemoAccountOptions demoAccount,
    IAccessTokenIssuer tokens,
    TimeProvider timeProvider,
    ILogger<ChangePasswordUseCase> logger) : IChangePasswordUseCase
{
    public const string CurrentMissingMessage = "Informe a senha atual.";
    public const string CurrentWrongMessage =
        "A senha atual está incorreta. Depois de várias tentativas seguidas, a troca fica pausada por alguns minutos.";
    public const string NewMissingMessage = "Informe a senha nova.";
    public const string SameAsCurrentMessage = "A senha nova precisa ser diferente da atual.";
    public const string DemoAccountMessage = "A senha da conta de demonstração não pode ser trocada.";
    public const string CredentialChangedMessage = "A senha desta conta acabou de mudar. Tente de novo.";
    public const string NoPasswordMessage = "Esta conta não tem senha para trocar.";
    public const string PausedMessage =
        "A troca de senha está pausada, porque a senha atual foi informada errada várias vezes. "
        + "Espere alguns minutos e tente de novo.";

    // A ordem das recusas é a da RN-21, e a dos passos, a da D-18.
    public async Task<ApiResponse<AuthResult>> ExecuteAsync(ChangePasswordRequest request, string? refreshToken)
    {
        if (string.IsNullOrEmpty(refreshToken))
        {
            return SessionRefusals.Ended<AuthResult>();
        }

        var presented = RefreshTokenSecret.HashOf(refreshToken);

        // Passo 1, só para não calcular hash à toa: quem decide é o passo 4. É aqui que o reuso revoga a sessão
        // (RN-10).
        var first = await sessions.ChangeByTokenAsync(
            presented,
            session => Blocked(session, presented, timeProvider.GetUtcNow()) ?? new Outcome(session.UserId));

        if (first is null)
        {
            return SessionRefusals.Ended<AuthResult>();
        }

        if (first.Refusal is { } refusal)
        {
            return SessionRefusals.For<AuthResult>(refusal, first.UserId, logger);
        }

        if (await accounts.FindAsync(first.UserId) is not { } account)
        {
            return SessionRefusals.Ended<AuthResult>();
        }

        if (string.Equals(demoAccount.Email?.Value, account.Email, StringComparison.OrdinalIgnoreCase))
        {
            return ApiResponse<AuthResult>.Error(403, DemoAccountMessage);
        }

        if (!account.HasPassword)
        {
            return NoPassword();
        }

        if (first.PauseLeft is { } pauseLeft)
        {
            return Paused(pauseLeft);
        }

        var current = request.CurrentPassword;

        if (PasswordRules.IsMissing(current))
        {
            return ApiResponse<AuthResult>.BadRequest(CurrentMissingMessage, fields: ["currentPassword"]);
        }

        if (FindNewPasswordProblem(request.NewPassword, current, account.Email) is { } problem)
        {
            return ApiResponse<AuthResult>.BadRequest(problem, fields: ["newPassword"]);
        }

        // Passo 3, sem transação aberta. Os dois sempre, confira ou não a atual: o passo 4 pode responder o mesmo às
        // duas, e o tempo diria qual era (D-18).
        var check = await accounts.CheckPasswordAsync(account.Id, current);
        var newHash = accounts.HashPassword(request.NewPassword!);

        if (check is null)
        {
            return NoPassword();
        }

        // Um por pedido, e não por tentativa: é por ele que o repositório reconhece o que já gravou (D-19).
        var next = RefreshTokenSecret.Generate();

        // Passo 4. Roda com a conta e a sessão travadas, e de novo se a conexão cair: só muda o que recebe.
        var change = await sessions.ChangeWithAccountAsync(presented, (session, locked) =>
        {
            // A hora é lida depois da trava: quem esperou usa a hora em que de fato troca.
            var now = timeProvider.GetUtcNow();

            if (Blocked(session, presented, now) is { } blocked)
            {
                return blocked;
            }

            // A senha mudou depois da conferência (RN-23): o que ela disse não vale mais, e nada conta.
            if (locked.CredentialStamp != check.CredentialStamp)
            {
                return new Outcome(session.UserId) { CredentialChanged = true };
            }

            var attempt = session.AttemptPassword(check.Matches, now);

            if (attempt == PasswordAttempt.Accepted)
            {
                session.Exchange(presented, next.Hash, now);
                locked.ReplacePassword(newHash, now);
            }

            return new Outcome(session.UserId) { Attempt = attempt, SessionExpiresAt = session.ExpiresAt };
        });

        if (change is null)
        {
            return SessionRefusals.Ended<AuthResult>();
        }

        var outcome = change.Result;

        if (outcome.Refusal is { } lateRefusal)
        {
            return SessionRefusals.For<AuthResult>(lateRefusal, outcome.UserId, logger);
        }

        if (outcome.PauseLeft is { } latePauseLeft)
        {
            return Paused(latePauseLeft);
        }

        if (outcome.CredentialChanged)
        {
            return ApiResponse<AuthResult>.Conflict(CredentialChangedMessage);
        }

        if (outcome.Attempt != PasswordAttempt.Accepted)
        {
            return Wrong(outcome);
        }

        logger.LogInformation(
            "Senha trocada na conta {UserId}. Outras sessões encerradas: {Sessions}.",
            account.Id, change.OtherSessionsEnded);

        return ApiResponse<AuthResult>.Ok(
            AuthResult.From(account, tokens.Issue(account.Id), next, outcome.SessionExpiresAt));
    }

    // O que impede a troca antes de olhar a senha: o token e a pausa. null: nada impede.
    private static Outcome? Blocked(Session session, byte[] presented, DateTimeOffset now)
    {
        if (session.FindRefusal(presented, now) is { } refusal)
        {
            return new Outcome(session.UserId) { Refusal = refusal };
        }

        return session.IsPasswordChangePaused(now)
            ? new Outcome(session.UserId) { PauseLeft = session.PasswordPausedUntil - now }
            : null;
    }

    private string? FindNewPasswordProblem(string? newPassword, string currentPassword, string email)
    {
        if (PasswordRules.IsMissing(newPassword))
        {
            return NewMissingMessage;
        }

        EmailAddress.TryCreate(email, out var address);

        // Os dois valores vêm de quem pediu: não há segredo do servidor nesta comparação (D-13).
        return passwordRules.FindProblem(newPassword, address)
            ?? (string.Equals(newPassword, currentPassword, StringComparison.Ordinal) ? SameAsCurrentMessage : null);
    }

    // Nunca 401, que o front lê como sessão encerrada (RN-21). O quinto erro ainda responde isto (D-15).
    private ApiResponse<AuthResult> Wrong(Outcome outcome)
    {
        logger.LogInformation("Senha atual errada na troca de senha da conta {UserId}.", outcome.UserId);

        if (outcome.Attempt == PasswordAttempt.WrongAndPaused)
        {
            logger.LogWarning(
                "Troca de senha da conta {UserId} pausada por {Minutes} minutos depois de {Attempts} erros seguidos.",
                outcome.UserId, SessionRules.PasswordPause.TotalMinutes, SessionRules.MaxPasswordFailures);
        }

        return ApiResponse<AuthResult>.BadRequest(CurrentWrongMessage, fields: ["currentPassword"]);
    }

    private static ApiResponse<AuthResult> NoPassword() => ApiResponse<AuthResult>.Error(403, NoPasswordMessage);

    private static ApiResponse<AuthResult> Paused(TimeSpan timeLeft) =>
        ApiResponse<AuthResult>.TooManyRequests(PausedMessage, timeLeft);

    // O que se decidiu com a sessão travada, para responder e registrar depois da gravação. Sem nada preenchido além da
    // conta, não é sucesso: só Attempt igual a Accepted é.
    private sealed record Outcome(Guid UserId)
    {
        public TokenExchange? Refusal { get; init; }

        public TimeSpan? PauseLeft { get; init; }

        public bool CredentialChanged { get; init; }

        public PasswordAttempt? Attempt { get; init; }

        public DateTimeOffset SessionExpiresAt { get; init; }
    }
}
