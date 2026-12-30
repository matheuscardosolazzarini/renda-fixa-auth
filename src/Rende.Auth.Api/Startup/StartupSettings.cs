using System.Globalization;
using System.Net;
using Rende.Auth.Application.Accounts;
using Rende.Auth.Application.Passwords;
using Rende.Auth.Infrastructure;
using Rende.Auth.Infrastructure.Security;
using IPNetwork = System.Net.IPNetwork;

namespace Rende.Auth.Api.Startup;

// A configuração já conferida (RN-18). A leitura não tem efeito nenhum: nada é gerado nem gravado antes de tudo passar.
// Para no primeiro erro, como na renda-fixa-api. O arquivo da chave é conferido por quem o lê, logo depois.
internal sealed class StartupSettings
{
    public required string ConnectionString { get; init; }

    public required string SigningKeyPath { get; init; }

    public required bool GenerateSigningKeyIfMissing { get; init; }

    public required AccessTokenOptions AccessTokens { get; init; }

    public required bool RegistrationEnabled { get; init; }

    // Lida uma vez, aqui, e entregue à composição.
    public required CommonPasswords CommonPasswords { get; init; }

    public required DemoUserSettings? DemoUser { get; init; }

    public required int LoginsPerMinute { get; init; }

    public required int RegistrationsPerMinute { get; init; }

    public required int PasswordChangesPerMinute { get; init; }

    public required int RequestsPerMinute { get; init; }

    public required IReadOnlyList<IPNetwork> KnownNetworks { get; init; }

    public required string[] AllowedHosts { get; init; }

    public static StartupSettings Read(IConfiguration configuration)
    {
        CommonPasswords commonPasswords;

        return new StartupSettings
        {
            ConnectionString = ReadConnectionString(configuration),
            SigningKeyPath = configuration["SigningKey:Path"] ?? string.Empty,
            GenerateSigningKeyIfMissing = ReadFlag(configuration, "SigningKey:GenerateIfMissing"),
            AccessTokens = ReadAccessTokens(configuration),
            RegistrationEnabled = ReadFlag(configuration, "Registration:Enabled"),
            LoginsPerMinute = ReadPositiveInt(configuration, "RateLimiting:LoginsPerMinute", 10),
            RegistrationsPerMinute = ReadPositiveInt(configuration, "RateLimiting:RegistrationsPerMinute", 5),
            PasswordChangesPerMinute = ReadPositiveInt(configuration, "RateLimiting:PasswordChangesPerMinute", 5),
            RequestsPerMinute = ReadPositiveInt(configuration, "RateLimiting:RequestsPerMinute", 120),
            KnownNetworks = ReadKnownNetworks(configuration),
            AllowedHosts = ReadAllowedHosts(configuration),
            CommonPasswords = commonPasswords = LoadCommonPasswords(),
            DemoUser = ReadDemoUser(configuration, new PasswordRules(commonPasswords)),
        };
    }

    private static string ReadConnectionString(IConfiguration configuration)
    {
        var value = configuration.GetConnectionString("DefaultConnection");

        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidConfigurationException(
                "ConnectionStrings:DefaultConnection não foi informada. Indique a conexão com o banco PostgreSQL "
                + "(variável de ambiente ConnectionStrings__DefaultConnection).");
        }

        if (!DependencyInjection.CanReadConnectionString(value))
        {
            throw new InvalidConfigurationException(
                "ConnectionStrings:DefaultConnection não é uma connection string que o serviço consiga ler. Use o "
                + "formato Host=...;Database=...;Username=...;Password=...");
        }

        return value;
    }

    // Sem a chave, desligado. Presente, só true ou false: um valor vazio ou "1" não é adivinhado.
    private static bool ReadFlag(IConfiguration configuration, string key)
    {
        var value = configuration[key];

        if (value is null)
        {
            return false;
        }

        return bool.TryParse(value, out var flag)
            ? flag
            : throw new InvalidConfigurationException(
                $"{key} só aceita true ou false. Corrija o valor ou remova a chave, que então vale false.");
    }

    private static AccessTokenOptions ReadAccessTokens(IConfiguration configuration)
    {
        var issuer = configuration["Jwt:Issuer"];
        if (string.IsNullOrWhiteSpace(issuer))
        {
            throw new InvalidConfigurationException(
                "Jwt:Issuer está vazia. Informe o emissor dos tokens, o mesmo que a API de renda fixa confere, como "
                + "rende-auth.");
        }

        var audience = configuration["Jwt:Audience"];
        if (string.IsNullOrWhiteSpace(audience))
        {
            throw new InvalidConfigurationException(
                "Jwt:Audience está vazia. Informe a audiência dos tokens, a mesma que a API de renda fixa confere, "
                + "como rende-api.");
        }

        return new AccessTokenOptions(issuer, audience);
    }

    private static int ReadPositiveInt(IConfiguration configuration, string key, int defaultValue)
    {
        var value = configuration[key];

        if (value is null)
        {
            return defaultValue;
        }

        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number > 0
            ? number
            : throw new InvalidConfigurationException(
                $"{key} precisa ser um número inteiro maior que zero. Corrija o valor ou remova a chave, que então "
                + $"vale {defaultValue}.");
    }

    private static IReadOnlyList<IPNetwork> ReadKnownNetworks(IConfiguration configuration)
    {
        var section = configuration.GetSection("ForwardedHeaders:KnownNetworks");

        // Escrita como um valor só, a lista não teria entrada nenhuma e seria ignorada em silêncio.
        if (!string.IsNullOrEmpty(section.Value))
        {
            throw new InvalidConfigurationException(
                "ForwardedHeaders:KnownNetworks é uma lista e foi informada como um valor só. Informe cada rede numa "
                + "posição, como em ForwardedHeaders:KnownNetworks:0 (em variável de ambiente, "
                + "ForwardedHeaders__KnownNetworks__0).");
        }

        return [.. section.GetChildren().Select(ReadNetwork)];
    }

    // O .NET 10 aceita um endereço com bits de máquina, como 10.0.0.1/8, e passaria a confiar na rede inteira. Aqui ele
    // é recusado, como no .NET 8 da renda-fixa-api.
    private static IPNetwork ReadNetwork(IConfigurationSection entry)
    {
        if (entry.Value is { } value
            && IPNetwork.TryParse(value, out var network)
            && IPAddress.TryParse(value.AsSpan(0, value.IndexOf('/')), out var address)
            && address.Equals(network.BaseAddress))
        {
            return network;
        }

        throw new InvalidConfigurationException(
            $"{entry.Path} não é uma rede no formato CIDR. Informe o endereço da rede e o prefixo, como 10.0.0.0/8.");
    }

    // O filtro nativo trata a lista vazia como "qualquer host", sem avisar.
    private static string[] ReadAllowedHosts(IConfiguration configuration)
    {
        var hosts = configuration["AllowedHosts"]?.Split(
            ';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

        return hosts.Length > 0
            ? hosts
            : throw new InvalidConfigurationException(
                "AllowedHosts está vazia. Informe os nomes pelos quais o serviço é chamado, separados por ponto e "
                + "vírgula, como localhost;auth.");
    }

    private static CommonPasswords LoadCommonPasswords()
    {
        try
        {
            return CommonPasswords.Load();
        }
        catch (InvalidOperationException)
        {
            throw new InvalidConfigurationException(
                "A lista de senhas comuns embutida no serviço está ausente ou vazia. Reinstale o serviço com uma "
                + "imagem íntegra.");
        }
    }

    // As duas chaves ou nenhuma (RN-16). Uma chave presente e vazia conta como informada, e é recusada.
    private static DemoUserSettings? ReadDemoUser(IConfiguration configuration, PasswordRules passwordRules)
    {
        var email = configuration["DemoUser:Email"];
        var password = configuration["DemoUser:Password"];

        if (email is null && password is null)
        {
            return null;
        }

        if (email is null)
        {
            throw new InvalidConfigurationException(
                "DemoUser:Email não foi informada. Informe-a junto com DemoUser:Password, ou remova as duas.");
        }

        if (password is null)
        {
            throw new InvalidConfigurationException(
                "DemoUser:Password não foi informada. Informe-a junto com DemoUser:Email, ou remova as duas.");
        }

        if (!EmailAddress.TryCreate(email, out var address))
        {
            throw new InvalidConfigurationException(
                "DemoUser:Email não é um e-mail válido. Use um endereço como nome@exemplo.com, ou remova "
                + "DemoUser:Email e DemoUser:Password.");
        }

        return passwordRules.FindProblem(password, address) is { } problem
            ? throw new InvalidConfigurationException($"DemoUser:Password não pode ser usada. {problem}")
            : new DemoUserSettings(address, password);
    }
}

// É classe, e não record, porque o ToString gerado imprimiria a senha.
internal sealed class DemoUserSettings(EmailAddress email, string password)
{
    public EmailAddress Email { get; } = email;

    public string Password { get; } = password;
}
