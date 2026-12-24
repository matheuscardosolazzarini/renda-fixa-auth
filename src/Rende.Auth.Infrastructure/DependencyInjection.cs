using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Passwords;
using Rende.Auth.Application.Sessions;
using Rende.Auth.Application.Tokens;
using Rende.Auth.Infrastructure.Identity;
using Rende.Auth.Infrastructure.Repositories;
using Rende.Auth.Infrastructure.Security;

namespace Rende.Auth.Infrastructure;

public static class DependencyInjection
{
    // Número da OWASP Password Storage para PBKDF2-HMAC-SHA512, o algoritmo do hasher do Identity.
    private const int PasswordHashIterations = 220_000;

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string connectionString)
    {
        // As duas opções levam valor de coluna e de parâmetro ao log, com o e-mail e os hashes (RN-20). Valem como
        // false, qualquer que seja a connection string informada.
        var safeConnectionString = new NpgsqlConnectionStringBuilder(connectionString)
        {
            IncludeErrorDetail = false,
            LogParameters = false,
        }.ConnectionString;

        services.AddDbContext<AuthDbContext>(options => options.UseNpgsql(
            safeConnectionString,
            npgsql => npgsql.ExecutionStrategy(
                dependencies => new DroppedConnectionExecutionStrategy(dependencies))));

        // Sem Stores.SchemaVersion nem Stores.MaxLengthForKeys: o modelo em execução divergiria da migração.
        services
            .AddIdentityCore<AuthUser>(options =>
            {
                // Segunda trava da RN-02; quem decide é a PasswordRules. Sem regra de composição (NIST SP 800-63B-4).
                options.Password.RequiredLength = PasswordRules.MinLength;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequiredUniqueChars = 1;

                options.User.RequireUniqueEmail = true;
                // Vazio: o padrão recusa endereços válidos com apóstrofo. Quem valida o e-mail é o EmailAddress.
                options.User.AllowedUserNameCharacters = string.Empty;
            })
            .AddEntityFrameworkStores<AuthDbContext>();

        services.Configure<PasswordHasherOptions>(options => options.IterationCount = PasswordHashIterations);

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<DummyPasswordHash>();
        services.AddScoped<IAccountService, IdentityAccountService>();
        services.AddScoped<ISessionRepository, SessionRepository>();

        return services;
    }

    // A chave é lida por LoadSigningKey, na partida: com a chave recusada, sai uma SigningKeyException com a mensagem
    // da RN-18.
    public static IServiceCollection AddAccessTokens(
        this IServiceCollection services,
        string signingKeyPath,
        bool generateSigningKeyIfMissing,
        AccessTokenOptions options)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(provider => SigningKey.Load(
            signingKeyPath, generateSigningKeyIfMissing, provider.GetRequiredService<ILogger<SigningKey>>()));
        services.AddSingleton<IPublicKeySource>(provider => provider.GetRequiredService<SigningKey>());
        services.AddSingleton(options);
        services.AddSingleton<IAccessTokenIssuer, AccessTokenIssuer>();

        return services;
    }

    // Montar o data source confere a connection string inteira, sem abrir conexão. A mensagem do Npgsql não sai daqui:
    // ela repete pedaços do valor.
    public static bool CanReadConnectionString(string connectionString)
    {
        try
        {
            using var dataSource = NpgsqlDataSource.Create(connectionString);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // Chamado na partida: sem a chave, o serviço não sobe (RN-17).
    public static void LoadSigningKey(this IServiceProvider services) => services.GetRequiredService<SigningKey>();

    // Chamado na partida: gerado só no primeiro login, o hash falso dobraria o tempo daquele pedido.
    public static void CreateDummyPasswordHash(this IServiceProvider services) =>
        services.GetRequiredService<DummyPasswordHash>();
}
