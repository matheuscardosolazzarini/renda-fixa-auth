using Microsoft.Extensions.Logging;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Common;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.Passwords;
using Rende.Auth.Application.Sessions;

namespace Rende.Auth.Application.UseCases;

public interface ILoginUseCase
{
    Task<ApiResponse<AuthResult>> ExecuteAsync(LoginRequest request, string? refreshToken);
}

public sealed class LoginUseCase(IAccountService accounts, SessionOpener sessionOpener, ILogger<LoginUseCase> logger)
    : ILoginUseCase
{
    // Um texto só para todas as recusas, para não dizer se a conta existe (RN-04).
    public const string RefusedMessage =
        "E-mail ou senha incorretos. Depois de várias tentativas seguidas, a entrada fica bloqueada por alguns minutos.";

    public async Task<ApiResponse<AuthResult>> ExecuteAsync(LoginRequest request, string? refreshToken)
    {
        if (!EmailAddress.TryCreate(request.Email, out var email))
        {
            return ApiResponse<AuthResult>.BadRequest(EmailAddress.ProblemWith(request.Email), fields: ["email"]);
        }

        // Só a senha não informada é recusada aqui: tamanho e lista valem para a senha nova, e não para entrar.
        if (PasswordRules.IsMissing(request.Password))
        {
            return ApiResponse<AuthResult>.BadRequest(PasswordRules.MissingMessage, fields: ["password"]);
        }

        var account = await accounts.AuthenticateAsync(email, request.Password);

        // O motivo da recusa e o bloqueio vão para o log de quem confere a senha.
        if (account is null)
        {
            return ApiResponse<AuthResult>.Error(401, RefusedMessage);
        }

        // A senha foi trocada durante a conferência (RN-23): por fora, é a mesma recusa.
        if (await sessionOpener.OpenAsync(account, refreshToken) is not { } opened)
        {
            logger.LogInformation("Login recusado: a senha da conta {UserId} mudou durante a entrada.", account.Id);
            return ApiResponse<AuthResult>.Error(401, RefusedMessage);
        }

        logger.LogInformation("Login certo na conta {UserId}.", account.Id);

        return ApiResponse<AuthResult>.Ok(opened);
    }
}
