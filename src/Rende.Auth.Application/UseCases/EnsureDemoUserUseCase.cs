using Microsoft.Extensions.Logging;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Common;
using Rende.Auth.Application.Passwords;

namespace Rende.Auth.Application.UseCases;

public interface IEnsureDemoUserUseCase
{
    Task<ApiResponse<object>> ExecuteAsync(string? email, string? password);
}

// Não passa pelo cadastro: vale mesmo com ele fechado e não abre sessão (RN-16).
public sealed class EnsureDemoUserUseCase(
    IAccountService accounts,
    PasswordRules passwordRules,
    ILogger<EnsureDemoUserUseCase> logger) : IEnsureDemoUserUseCase
{
    public async Task<ApiResponse<object>> ExecuteAsync(string? email, string? password)
    {
        if (!EmailAddress.TryCreate(email, out var address))
        {
            return ApiResponse<object>.BadRequest(EmailAddress.ProblemWith(email), fields: ["email"]);
        }

        if (passwordRules.FindProblem(password, address) is { } problem)
        {
            return ApiResponse<object>.BadRequest(problem, fields: ["password"]);
        }

        // null: o e-mail já tem conta, e nada muda nela, nem a senha.
        if (await accounts.CreateAsync(address, password!) is { } account)
        {
            logger.LogInformation("Conta {UserId} criada.", account.Id);
        }

        logger.LogWarning("Usuário de demonstração configurado: a senha dele é pública. Use só no ambiente local.");

        return ApiResponse<object>.NoContent();
    }
}
