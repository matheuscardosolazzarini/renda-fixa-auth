using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Rende.Auth.Application.Passwords;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Application.UseCases;

namespace Rende.Auth.Application;

public static class DependencyInjection
{
    // O cadastro vem fechado: só quem liga a configuração o abre (RN-03).
    public static IServiceCollection AddApplication(
        this IServiceCollection services, CommonPasswords commonPasswords, bool registrationEnabled = false)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(new RegistrationOptions(registrationEnabled));
        // Lida por quem compõe o serviço, antes daqui: sem a lista, ele não sobe.
        services.AddSingleton(commonPasswords);
        services.AddSingleton<PasswordRules>();
        services.AddScoped<SessionOpener>();

        services.AddScoped<IRegisterUseCase, RegisterUseCase>();
        services.AddScoped<ILoginUseCase, LoginUseCase>();
        services.AddScoped<IRefreshUseCase, RefreshUseCase>();
        services.AddScoped<ILogoutUseCase, LogoutUseCase>();
        services.AddScoped<IEnsureDemoUserUseCase, EnsureDemoUserUseCase>();

        return services;
    }
}
