using Microsoft.Extensions.Logging;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Common;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.Passwords;
using Rende.Auth.Application.Sessions;

namespace Rende.Auth.Application.UseCases;

public interface IRegisterUseCase
{
    Task<ApiResponse<AuthResult>> ExecuteAsync(RegisterRequest request, string? refreshToken);
}

public sealed class RegisterUseCase(
    RegistrationOptions options,
    IAccountService accounts,
    PasswordRules passwordRules,
    SessionOpener sessionOpener,
    ILogger<RegisterUseCase> logger) : IRegisterUseCase
{
    public const string ClosedMessage = "O cadastro de novas contas está fechado no momento.";
    public const string EmailTakenMessage = "Já existe uma conta com este e-mail. Entre com a sua senha.";

    public async Task<ApiResponse<AuthResult>> ExecuteAsync(RegisterRequest request, string? refreshToken)
    {
        // Antes de qualquer conferência: fechado, a resposta não diz nada sobre o e-mail (RN-03).
        if (!options.Enabled)
        {
            return ApiResponse<AuthResult>.Error(403, ClosedMessage);
        }

        if (!EmailAddress.TryCreate(request.Email, out var email))
        {
            return ApiResponse<AuthResult>.BadRequest(EmailAddress.ProblemWith(request.Email), fields: ["email"]);
        }

        if (passwordRules.FindProblem(request.Password, email) is { } problem)
        {
            return ApiResponse<AuthResult>.BadRequest(problem, fields: ["password"]);
        }

        var account = await accounts.CreateAsync(email, request.Password!);

        if (account is null)
        {
            return ApiResponse<AuthResult>.Conflict(EmailTakenMessage, fields: ["email"]);
        }

        logger.LogInformation("Conta {UserId} criada.", account.Id);

        // Só acontece se alguém entrou e trocou a senha logo depois da criação (RN-23): o texto do e-mail já
        // cadastrado é o que a pessoa deve fazer.
        return await sessionOpener.OpenAsync(account, refreshToken) is { } opened
            ? ApiResponse<AuthResult>.Created(opened)
            : ApiResponse<AuthResult>.Conflict(EmailTakenMessage, fields: ["email"]);
    }
}
