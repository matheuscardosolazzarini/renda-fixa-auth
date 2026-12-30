using System.Security.Cryptography;

namespace Rende.Auth.Api.Tests;

// O que um caso de recusa mexe: a configuração e a pasta da chave. Todo valor que não pode aparecer na saída tem "zq9".
public sealed class RefusalSetup : IDisposable
{
    private readonly List<IDisposable> _resources = [];

    public RefusalSetup()
    {
        Folder = Directory.CreateTempSubdirectory("rende-auth-zq9-").FullName;
        KeyPath = Path.Combine(Folder, "zq9.pem");

        // Tudo válido e com a chave por gerar: quem recusa é só o que o caso mudar, e nada pode ter sido gerado.
        Settings = new Dictionary<string, string>
        {
            ["ConnectionStrings:DefaultConnection"] =
                "Host=127.0.0.1;Port=1;Database=zq9banco;Username=zq9usuario;Password=zq9senha-do-banco;Timeout=1",
            ["SigningKey:Path"] = KeyPath,
            ["SigningKey:GenerateIfMissing"] = "true",
            ["Logging:LogLevel:Default"] = "Trace",
            ["Logging:LogLevel:Microsoft.AspNetCore"] = "Trace",
        };
    }

    public Dictionary<string, string> Settings { get; }

    public string Folder { get; }

    public string KeyPath { get; }

    // Uma pasta sem appsettings.json: só assim uma chave que ele traz fica ausente.
    public bool WithoutSettingsFile { get; set; }

    public void Keep(IDisposable resource) => _resources.Add(resource);

    public void Dispose()
    {
        foreach (var resource in _resources)
        {
            resource.Dispose();
        }

        Directory.Delete(Folder, recursive: true);
    }
}

public sealed record RefusalResult(
    int? ExitCode, string Output, string Error, IReadOnlyList<string> FilesBefore, IReadOnlyList<string> FilesAfter);

// Cada caso é um processo. Os casos rodam juntos, poucos por vez, quando a classe começa; cada teste confere o seu.
public sealed class StartupRefusals : IAsyncLifetime
{
    private const string NotAccepted =
        "SigningKey:Path não tem uma chave aceita. O arquivo precisa ter um único bloco PEM, com uma chave privada EC "
        + "P-256 sem senha, e mais nada.";

    private static readonly Dictionary<string, (string Message, Action<RefusalSetup> Arrange)> Cases = BuildCases();

    private readonly SemaphoreSlim _processes = new(Math.Clamp(Environment.ProcessorCount / 2, 2, 6));
    private readonly Dictionary<string, Task<RefusalResult>> _runs = [];

    public static TheoryData<string> Names => [.. Cases.Keys];

    public static string MessageOf(string name) => Cases[name].Message;

    public Task<RefusalResult> ResultOf(string name) => _runs[name];

    public ValueTask InitializeAsync()
    {
        foreach (var (name, (_, arrange)) in Cases)
        {
            _runs[name] = RunAsync(arrange);
        }

        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        Task all = Task.WhenAll(_runs.Values);
        await all.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _processes.Dispose();
    }

    private async Task<RefusalResult> RunAsync(Action<RefusalSetup> arrange)
    {
        await _processes.WaitAsync();
        try
        {
            using var setup = new RefusalSetup();
            arrange(setup);
            var before = Snapshot(setup.Folder);

            var emptyFolder = setup.WithoutSettingsFile
                ? Directory.CreateTempSubdirectory("rende-auth-zq9-vazia-").FullName
                : null;
            try
            {
                await using var service =
                    await ServiceProcess.StartAsync(setup.Settings, workingDirectory: emptyFolder);

                return new RefusalResult(
                    service.ExitCode, service.Output, service.Error, before, Snapshot(setup.Folder));
            }
            finally
            {
                if (emptyFolder is not null)
                {
                    Directory.Delete(emptyFolder, recursive: true);
                }
            }
        }
        finally
        {
            _processes.Release();
        }
    }

    // Nome e conteúdo de cada arquivo. O que está travado por outro caso de uso do arquivo entra só pelo nome.
    private static List<string> Snapshot(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order().Select(Describe)];

    private static string Describe(string path)
    {
        try
        {
            return $"{path} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}";
        }
        catch (IOException)
        {
            return path;
        }
    }

    private static Dictionary<string, (string, Action<RefusalSetup>)> BuildCases()
    {
        var cases = new Dictionary<string, (string, Action<RefusalSetup>)>();

        AddConnectionString(cases);
        AddSigningKey(cases);
        AddBooleans(cases);
        AddJwt(cases);
        AddDemoUser(cases);
        AddLimits(cases);
        AddNetworks(cases);
        AddHosts(cases);

        return cases;
    }

    private static void AddConnectionString(Dictionary<string, (string, Action<RefusalSetup>)> cases)
    {
        const string key = "ConnectionStrings:DefaultConnection";
        const string missing =
            "ConnectionStrings:DefaultConnection não foi informada. Indique a conexão com o banco PostgreSQL "
            + "(variável de ambiente ConnectionStrings__DefaultConnection).";
        const string unreadable =
            "ConnectionStrings:DefaultConnection não é uma connection string que o serviço consiga ler. Use o formato "
            + "Host=...;Database=...;Username=...;Password=...";

        cases["conexao ausente"] = (missing, setup => setup.Settings.Remove(key));
        cases["conexao vazia"] = (missing, setup => setup.Settings[key] = "");
        cases["conexao em branco"] = (missing, setup => setup.Settings[key] = "   ");

        (string Name, string Value)[] values =
        [
            ("sem formato", "zq9-nao-e-connection-string"),
            ("chave desconhecida", "Host=zq9host;Chavezq9=zq9"),
            ("porta que nao e numero", "Host=zq9host;Port=zq9porta"),
            ("porta fora da faixa", "Host=zq9host;Port=0;Password=zq9senha"),
            ("sem host", "Database=zq9banco;Username=zq9usuario;Password=zq9senha"),
        ];
        foreach (var (name, value) in values)
        {
            cases[$"conexao {name}"] = (unreadable, setup => setup.Settings[key] = value);
        }
    }

    private static void AddSigningKey(Dictionary<string, (string, Action<RefusalSetup>)> cases)
    {
        const string key = "SigningKey:Path";
        const string missing = "SigningKey:Path não foi informada. Indique o arquivo PEM com a chave privada EC P-256.";
        const string noFile =
            "SigningKey:Path aponta para um arquivo que não existe ou que o serviço não alcança. Coloque nele uma "
            + "chave privada EC P-256 em PEM.";

        cases["chave ausente"] = (missing, setup => setup.Settings.Remove(key));
        cases["chave vazia"] = (missing, setup => setup.Settings[key] = "");
        cases["chave sem arquivo e sem geracao"] =
            (noFile, setup => setup.Settings.Remove("SigningKey:GenerateIfMissing"));
        cases["chave sem arquivo e geracao false"] =
            (noFile, setup => setup.Settings["SigningKey:GenerateIfMissing"] = "false");
        cases["chave que e uma pasta"] = (
            "SigningKey:Path aponta para uma pasta. Indique o arquivo PEM da chave.",
            setup => setup.Settings[key] = setup.Folder);
        cases["chave que nao da para gerar"] = (
            "SigningKey:Path não tem chave e o serviço não conseguiu gerar uma. Confira se a pasta existe e se o "
            + "serviço pode gravar nela.",
            setup => setup.Settings[key] = Path.Combine(setup.Folder, "zq9-sem-pasta", "zq9.pem"));
        cases["chave sem leitura"] = (
            "SigningKey:Path aponta para um arquivo que o serviço não consegue ler. Confira a permissão e o dono do "
            + "arquivo.",
            setup =>
            {
                WriteKey(setup, ECCurve.NamedCurves.nistP256);
                // Aberto sem compartilhar: o serviço não consegue ler, em qualquer sistema.
                setup.Keep(new FileStream(setup.KeyPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None));
            });

        cases["chave publica"] = (NotAccepted, setup =>
        {
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(setup.KeyPath, ecdsa.ExportSubjectPublicKeyInfoPem());
        });
        cases["chave RSA"] = (NotAccepted, setup =>
        {
            using var rsa = RSA.Create(2048);
            File.WriteAllText(setup.KeyPath, rsa.ExportPkcs8PrivateKeyPem());
        });
        cases["chave de outra curva"] = (NotAccepted, setup => WriteKey(setup, ECCurve.NamedCurves.nistP384));
        cases["chave em arquivo vazio"] = (NotAccepted, setup => File.WriteAllText(setup.KeyPath, ""));
        cases["chave com PEM quebrado"] = (NotAccepted, setup => File.WriteAllText(
            setup.KeyPath, "-----BEGIN PRIVATE KEY-----\nzq9zq9zq9\n-----END PRIVATE KEY-----\n"));
    }

    private static void AddBooleans(Dictionary<string, (string, Action<RefusalSetup>)> cases)
    {
        (string Name, string Value)[] values =
            [("vazio", ""), ("em branco", "  "), ("sim", "sim"), ("um", "1"), ("outro", "zq9-valor")];

        foreach (var key in new[] { "SigningKey:GenerateIfMissing", "Registration:Enabled" })
        {
            foreach (var (name, value) in values)
            {
                cases[$"{key} {name}"] = (
                    $"{key} só aceita true ou false. Corrija o valor ou remova a chave, que então vale false.",
                    setup => setup.Settings[key] = value);
            }
        }
    }

    private static void AddJwt(Dictionary<string, (string, Action<RefusalSetup>)> cases)
    {
        const string issuer =
            "Jwt:Issuer está vazia. Informe o emissor dos tokens, o mesmo que a API de renda fixa confere, como "
            + "rende-auth.";
        const string audience =
            "Jwt:Audience está vazia. Informe a audiência dos tokens, a mesma que a API de renda fixa confere, como "
            + "rende-api.";

        cases["emissor vazio"] = (issuer, setup => setup.Settings["Jwt:Issuer"] = "");
        cases["emissor em branco"] = (issuer, setup => setup.Settings["Jwt:Issuer"] = "  ");
        cases["audiencia vazia"] = (audience, setup => setup.Settings["Jwt:Audience"] = "");
        cases["audiencia em branco"] = (audience, setup => setup.Settings["Jwt:Audience"] = "  ");
        cases["emissor ausente"] = (issuer, setup =>
        {
            setup.WithoutSettingsFile = true;
            setup.Settings["AllowedHosts"] = "localhost";
            setup.Settings["Jwt:Audience"] = "rende-api";
        });
        cases["audiencia ausente"] = (audience, setup =>
        {
            setup.WithoutSettingsFile = true;
            setup.Settings["AllowedHosts"] = "localhost";
            setup.Settings["Jwt:Issuer"] = "rende-auth";
        });
    }

    private static void AddDemoUser(Dictionary<string, (string, Action<RefusalSetup>)> cases)
    {
        const string email = "zq9.pessoa@example.com";
        const string password = "zq9 cavalo bateria grampo";
        const string noEmail =
            "DemoUser:Email não foi informada. Informe-a junto com DemoUser:Password, ou remova as duas.";
        const string noPassword =
            "DemoUser:Password não foi informada. Informe-a junto com DemoUser:Email, ou remova as duas.";
        const string badEmail =
            "DemoUser:Email não é um e-mail válido. Use um endereço como nome@exemplo.com, ou remova DemoUser:Email e "
            + "DemoUser:Password.";
        const string badPassword = "DemoUser:Password não pode ser usada. ";

        void Add(string name, string message, string? givenEmail, string? givenPassword) =>
            cases[name] = (message, setup =>
            {
                if (givenEmail is not null)
                {
                    setup.Settings["DemoUser:Email"] = givenEmail;
                }

                if (givenPassword is not null)
                {
                    setup.Settings["DemoUser:Password"] = givenPassword;
                }
            });

        Add("demo so a senha", noEmail, null, password);
        Add("demo so o email", noPassword, email, null);
        Add("demo as duas vazias", badEmail, "", "");
        Add("demo email vazio", badEmail, "", password);
        Add("demo email sem arroba", badEmail, "zq9-sem-arroba", password);
        Add("demo senha vazia", badPassword + "Informe a senha.", email, "");
        Add("demo senha so de espacos", badPassword + "Informe a senha.", email, new string(' ', 20));
        Add("demo senha curta", badPassword + "A senha precisa ter pelo menos 15 caracteres.", email, "zq9 curta 1234");
        Add(
            "demo senha longa", badPassword + "A senha pode ter no máximo 128 caracteres.", email,
            "zq9" + new string('a', 126));
        Add("demo senha comum", badPassword + "Esta senha é muito comum. Escolha outra.", email, "ILoveYouILoveYou");
        Add(
            "demo senha igual ao email", badPassword + "A senha não pode ser igual ao e-mail.", email,
            email.ToUpperInvariant());
    }

    private static void AddLimits(Dictionary<string, (string, Action<RefusalSetup>)> cases)
    {
        (string Key, int Default)[] limits =
        [
            ("RateLimiting:LoginsPerMinute", 10),
            ("RateLimiting:RegistrationsPerMinute", 5),
            ("RateLimiting:RequestsPerMinute", 120),
            ("RateLimiting:PasswordChangesPerMinute", 5),
        ];
        (string Name, string Value)[] values =
        [
            ("zero", "0"), ("negativo", "-7777"), ("vazio", ""), ("texto", "zq9"), ("fracao", "2.5"),
            ("grande demais", "99999999999"),
        ];

        foreach (var (key, standard) in limits)
        {
            foreach (var (name, value) in values)
            {
                cases[$"{key} {name}"] = (
                    $"{key} precisa ser um número inteiro maior que zero. Corrija o valor ou remova a chave, que "
                    + $"então vale {standard}.",
                    setup => setup.Settings[key] = value);
            }
        }
    }

    private static void AddNetworks(Dictionary<string, (string, Action<RefusalSetup>)> cases)
    {
        const string key = "ForwardedHeaders:KnownNetworks";
        const string single =
            "ForwardedHeaders:KnownNetworks é uma lista e foi informada como um valor só. Informe cada rede numa "
            + "posição, como em ForwardedHeaders:KnownNetworks:0 (em variável de ambiente, "
            + "ForwardedHeaders__KnownNetworks__0).";

        static string Invalid(int index) =>
            $"ForwardedHeaders:KnownNetworks:{index} não é uma rede no formato CIDR. Informe o endereço da rede e o "
            + "prefixo, como 10.0.0.0/8.";

        cases["rede como valor unico"] = (single, setup => setup.Settings[key] = "10.0.0.0/8");
        cases["texto como valor unico"] = (single, setup => setup.Settings[key] = "zq9-rede");

        (string Name, string Value)[] values =
        [
            ("vazia", ""), ("texto", "zq9-rede"), ("sem prefixo", "10.0.0.1"), ("prefixo grande demais", "10.0.0.0/33"),
            ("com bits de maquina", "10.0.0.1/8"),
        ];
        foreach (var (name, value) in values)
        {
            cases[$"rede {name}"] = (Invalid(0), setup => setup.Settings[$"{key}:0"] = value);
        }

        cases["segunda rede invalida"] = (Invalid(1), setup =>
        {
            setup.Settings[$"{key}:0"] = "10.0.0.0/8";
            setup.Settings[$"{key}:1"] = "zq9-rede";
        });
    }

    private static void AddHosts(Dictionary<string, (string, Action<RefusalSetup>)> cases)
    {
        const string message =
            "AllowedHosts está vazia. Informe os nomes pelos quais o serviço é chamado, separados por ponto e vírgula, "
            + "como localhost;auth.";

        (string Name, string Value)[] values =
            [("vazia", ""), ("so separador", ";"), ("em branco", "   "), ("separadores e espacos", " ; ; ")];
        foreach (var (name, value) in values)
        {
            cases[$"hosts {name}"] = (message, setup => setup.Settings["AllowedHosts"] = value);
        }

        cases["hosts ausentes"] = (message, setup =>
        {
            setup.WithoutSettingsFile = true;
            setup.Settings["Jwt:Issuer"] = "rende-auth";
            setup.Settings["Jwt:Audience"] = "rende-api";
        });
    }

    private static void WriteKey(RefusalSetup setup, ECCurve curve)
    {
        using var ecdsa = ECDsa.Create(curve);
        File.WriteAllText(setup.KeyPath, ecdsa.ExportPkcs8PrivateKeyPem());
    }
}
