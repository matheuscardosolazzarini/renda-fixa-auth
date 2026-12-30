using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Passwords;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Application.UseCases;

namespace Rende.Auth.Application;

public static class DependencyInjection
{
    // O cadastro vem fechado: só quem liga a configuração o abre (RN-03). Sem o e-mail, nenhuma conta é de
    // demonstração.
    public static IServiceCollection AddApplication(
        this IServiceCollection services, CommonPasswords commonPasswords, bool registrationEnabled = false,
        EmailAddress? demoAccountEmail = null)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(new RegistrationOptions(registrationEnabled));
        services.AddSingleton(new DemoAccountOptions(demoAccountEmail));
        // Lida por quem compõe o serviço, antes daqui: sem a lista, ele não sobe.
        services.AddSingleton(commonPasswords);
        services.AddSingleton<PasswordRules>();
        services.AddScoped<SessionOpener>();

        services.AddScoped<IRegisterUseCase, RegisterUseCase>();
        services.AddScoped<ILoginUseCase, LoginUseCase>();
        services.AddScoped<IRefreshUseCase, RefreshUseCase>();
        services.AddScoped<ILogoutUseCase, LogoutUseCase>();
        services.AddScoped<IChangePasswordUseCase, ChangePasswordUseCase>();
        services.AddScoped<ILogoutAllUseCase, LogoutAllUseCase>();
        services.AddScoped<IEnsureDemoUserUseCase, EnsureDemoUserUseCase>();

        return services;
    }
}
