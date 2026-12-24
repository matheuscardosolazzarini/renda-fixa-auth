using System.Buffers.Text;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Rende.Auth.Application.Tokens;
using Rende.Auth.Infrastructure.Security;

namespace Rende.Auth.Infrastructure.Tests.Security;

public sealed class SigningKeyTests : SigningKeyTestBase
{
    public static bool IsNotWindows => !OperatingSystem.IsWindows();

    // RN-17: o que é aceito

    [Fact]
    public void Chave_privada_P256_em_PKCS8_e_aceita()
    {
        // Arrange
        WriteKeyFile(NewPrivateKeyPem());

        // Act
        var keys = Load().PublicKeys;

        // Assert
        Assert.Single(keys);
    }

    [Fact]
    public void Chave_privada_P256_no_formato_EC_PRIVATE_KEY_e_aceita()
    {
        // Arrange
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        WriteKeyFile(key.ExportECPrivateKeyPem() + "\n\n");

        // Act
        var keys = Load().PublicKeys;

        // Assert
        Assert.Equal(Base64Url.EncodeToString(key.ExportParameters(false).Q.X), Assert.Single(keys).X);
    }

    // RN-17: o que é recusado

    [Theory]
    [InlineData("chave pública")]
    [InlineData("RSA em PKCS8")]
    [InlineData("RSA em PKCS1")]
    [InlineData("curva P-384")]
    [InlineData("curva secp256k1, também de 256 bits")]
    [InlineData("curva brainpoolP256r1, também de 256 bits")]
    [InlineData("chave cifrada")]
    [InlineData("arquivo vazio")]
    [InlineData("só espaços")]
    [InlineData("texto que não é PEM")]
    [InlineData("PEM sem o fim")]
    [InlineData("PEM com base64 quebrado")]
    [InlineData("PEM com conteúdo que não é chave")]
    [InlineData("chave pública com rótulo de privada")]
    [InlineData("duas chaves privadas")]
    [InlineData("chave privada seguida da pública")]
    [InlineData("bloco EC PARAMETERS antes da chave")]
    [InlineData("texto antes do bloco")]
    [InlineData("chave seguida de um bloco cortado")]
    public void Arquivo_recusado_sem_repetir_o_conteudo_nem_o_caminho(string kind)
    {
        // Arrange
        var content = RefusedContent(kind);
        WriteKeyFile(content);

        // Act
        var exception = Record.Exception(() => Load());

        // Assert
        AssertRefused(exception, content);
    }

    [Fact]
    public void Arquivo_ausente_sem_a_opcao_de_gerar_e_recusado_e_nada_e_criado()
    {
        // Arrange
        Assert.False(File.Exists(KeyPath));

        // Act
        var exception = Record.Exception(() => Load());

        // Assert
        AssertRefused(exception);
        Assert.Empty(FilesInFolder());
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("", true)]
    [InlineData("   ", false)]
    [InlineData("   ", true)]
    public void Caminho_nao_informado_e_recusado(string path, bool generate)
    {
        // Arrange
        var load = () => Load(path, generate);

        // Act
        var exception = Record.Exception(load);

        // Assert
        var refusal = Assert.IsType<SigningKeyException>(exception);
        Assert.Contains("SigningKey:Path", refusal.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Caminho_que_e_uma_pasta_e_recusado(bool generate)
    {
        // Arrange
        Directory.CreateDirectory(KeyPath);

        // Act
        var exception = Record.Exception(() => Load(generate: generate));

        // Assert
        AssertRefused(exception);
        Assert.Empty(Directory.EnumerateFileSystemEntries(KeyPath));
        Assert.Equal(["signing.pem"], FilesInFolder());
    }

    // Como root, fora do Windows, a permissão é ignorada e a preparação falha: rode os testes com outro usuário.
    [Fact]
    public void Arquivo_sem_permissao_de_leitura_e_recusado()
    {
        // Arrange
        var content = NewPrivateKeyPem();
        WriteKeyFile(content);
        DenyRead(KeyPath);
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(KeyPath));

        // Act
        var exception = Record.Exception(() => Load());

        // Assert
        AssertRefused(exception, content);
    }

    [Fact]
    public void Arquivo_que_o_sistema_nao_deixa_abrir_e_recusado()
    {
        // Arrange
        var content = NewPrivateKeyPem();
        WriteKeyFile(content);
        using var holder = new FileStream(KeyPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        // Act
        var exception = Record.Exception(() => Load());

        // Assert
        AssertRefused(exception, content);
    }

    // RN-17: geração

    [Fact]
    public void Arquivo_ausente_e_gerado_com_a_opcao_ligada()
    {
        // Arrange
        Assert.False(File.Exists(KeyPath));

        // Act
        var keys = Load(generate: true).PublicKeys;

        // Assert
        var pem = File.ReadAllText(KeyPath);
        Assert.StartsWith("-----BEGIN PRIVATE KEY-----", pem);

        using var stored = ECDsa.Create();
        stored.ImportFromPem(pem);
        var parameters = stored.ExportParameters(false);
        // Pelo OID: o nome amigável da curva muda entre o Windows e o Linux.
        Assert.Equal(ECCurve.NamedCurves.nistP256.Oid.Value, parameters.Curve.Oid.Value);
        Assert.Equal(Base64Url.EncodeToString(parameters.Q.X), Assert.Single(keys).X);
    }

    [Theory]
    [InlineData("chave pública")]
    [InlineData("arquivo vazio")]
    [InlineData("texto que não é PEM")]
    [InlineData("curva P-384")]
    public void Arquivo_invalido_que_existe_nao_e_sobrescrito(string kind)
    {
        // Arrange
        var content = RefusedContent(kind);
        WriteKeyFile(content);

        // Act
        var exception = Record.Exception(() => Load(generate: true));

        // Assert
        AssertRefused(exception, content);
        Assert.Equal(content, File.ReadAllText(KeyPath));
        Assert.Equal(["signing.pem"], FilesInFolder());
    }

    [Fact]
    public void Chave_que_ja_existe_nao_e_trocada_com_a_geracao_ligada()
    {
        // Arrange
        var content = NewPrivateKeyPem();
        WriteKeyFile(content);
        var kid = Assert.Single(Load().PublicKeys).Kid;

        // Act
        var keys = Load(generate: true).PublicKeys;

        // Assert
        Assert.Equal(kid, Assert.Single(keys).Kid);
        Assert.Equal(content, File.ReadAllText(KeyPath));
    }

    [Fact]
    public void A_geracao_nao_deixa_arquivo_temporario()
    {
        // Arrange
        Assert.False(File.Exists(KeyPath));

        // Act
        Load(generate: true);

        // Assert
        Assert.Equal(["signing.pem"], FilesInFolder());
    }

    [Fact]
    public void Geracao_que_falha_nao_deixa_arquivo_temporario()
    {
        // Arrange
        // Nome maior que o sistema de arquivos aceita: o temporário é gravado e a troca de nome falha.
        var path = Path.Combine(Folder, new string('k', 300) + ".pem");

        // Act
        var exception = Record.Exception(() => Load(path, generate: true));

        // Assert
        AssertRefused(exception);
        Assert.Empty(FilesInFolder());
    }

    [Fact]
    public void Pasta_que_nao_existe_e_recusada_sem_ser_criada()
    {
        // Arrange
        var path = Path.Combine(Folder, "nao-existe", "signing.pem");

        // Act
        var exception = Record.Exception(() => Load(path, generate: true));

        // Assert
        AssertRefused(exception);
        Assert.Empty(FilesInFolder());
    }

    [Fact]
    public void Geracoes_simultaneas_terminam_com_a_mesma_chave()
    {
        // Várias rodadas, para a disputa pelo nome final acontecer de fato.
        for (var round = 0; round < 20; round++)
        {
            // Arrange
            const int instances = 8;
            var folder = Directory.CreateDirectory(Path.Combine(Folder, $"rodada-{round}")).FullName;
            var path = Path.Combine(folder, "signing.pem");
            var sources = Enumerable.Range(0, instances).Select(_ => BuildProvider(path, generate: true)).ToArray();
            var kids = new string[instances];
            var failures = new Exception?[instances];
            using var barrier = new Barrier(instances);
            var threads = Enumerable.Range(0, instances)
                .Select(i => new Thread(() =>
                {
                    barrier.SignalAndWait();
                    failures[i] = Record.Exception(
                        () => kids[i] = sources[i].GetRequiredService<IPublicKeySource>().PublicKeys[0].Kid);
                }))
                .ToList();

            // Act
            threads.ForEach(thread => thread.Start());
            threads.ForEach(thread => thread.Join());

            // Assert
            Assert.All(failures, Assert.Null);
            var stored = Assert.Single(Load(path).PublicKeys).Kid;
            Assert.All(kids, kid => Assert.Equal(stored, kid));
            Assert.Equal(["signing.pem"], Directory.EnumerateFiles(folder).Select(Path.GetFileName));
        }
    }

    [Fact(SkipUnless = nameof(IsNotWindows), Skip = "A permissão 0600 só existe fora do Windows.")]
    [UnsupportedOSPlatform("windows")]
    public void Chave_gerada_so_pode_ser_lida_e_escrita_pelo_dono()
    {
        // Arrange
        Assert.False(File.Exists(KeyPath));

        // Act
        Load(generate: true);

        // Assert
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(KeyPath));
    }

    // Avisos

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Com_a_geracao_ligada_sai_um_aviso_com_o_kid_sem_a_chave_nem_o_caminho(bool alreadyExists)
    {
        // Arrange
        if (alreadyExists)
        {
            WriteKeyFile(NewPrivateKeyPem());
        }

        // Act
        var kid = Assert.Single(Load(generate: true).PublicKeys).Kid;

        // Assert
        var warning = Assert.Single(Logs.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.Contains(kid, warning.Message);
        AssertLogIsClean(File.ReadAllText(KeyPath));
    }

    [Fact]
    public void Sem_a_geracao_ligada_nao_sai_aviso()
    {
        // Arrange
        WriteKeyFile(NewPrivateKeyPem());

        // Act
        Load();

        // Assert
        Assert.DoesNotContain(Logs.Entries, entry => entry.Level >= LogLevel.Warning);
    }

    [Theory]
    [InlineData(UnixFileMode.GroupRead)]
    [InlineData(UnixFileMode.OtherRead)]
    public void Arquivo_que_outros_usuarios_podem_ler_gera_aviso_so_fora_do_Windows(UnixFileMode extra)
    {
        // Arrange
        var content = NewPrivateKeyPem();
        WriteKeyFile(content);

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(KeyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | extra);
        }

        // Act
        Load();

        // Assert
        var warnings = Logs.Entries.Where(entry => entry.Level == LogLevel.Warning).ToList();
        Assert.Equal(OperatingSystem.IsWindows() ? 0 : 1, warnings.Count);
        AssertLogIsClean(content);
    }

    // RN-07

    [Fact]
    public void O_JWKS_publica_exatamente_os_sete_campos()
    {
        // Arrange
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        WriteKeyFile(key.ExportPkcs8PrivateKeyPem());

        // Act
        var published = JsonSerializer.SerializeToElement(Load().PublicKeys);

        // Assert
        var jwk = Assert.Single(published.EnumerateArray());
        Assert.Equal(
            ["alg", "crv", "kid", "kty", "use", "x", "y"],
            jwk.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal("EC", jwk.GetProperty("kty").GetString());
        Assert.Equal("P-256", jwk.GetProperty("crv").GetString());
        Assert.Equal("sig", jwk.GetProperty("use").GetString());
        Assert.Equal("ES256", jwk.GetProperty("alg").GetString());

        var point = key.ExportParameters(false).Q;
        Assert.Equal(Base64Url.EncodeToString(point.X), jwk.GetProperty("x").GetString());
        Assert.Equal(Base64Url.EncodeToString(point.Y), jwk.GetProperty("y").GetString());
    }

    [Fact]
    public void Coordenada_que_comeca_em_zero_continua_com_32_bytes()
    {
        // Arrange
        // Uma em cada 256 chaves tem o primeiro byte do x igual a zero: cortá-lo quebraria a validação na API.
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        while (key.ExportParameters(false).Q.X![0] != 0)
        {
            key.Dispose();
            key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        }

        WriteKeyFile(key.ExportPkcs8PrivateKeyPem());
        key.Dispose();

        // Act
        var jwk = Assert.Single(Load().PublicKeys);

        // Assert
        Assert.Equal(32, Base64Url.DecodeFromChars(jwk.X).Length);
        Assert.Equal(32, Base64Url.DecodeFromChars(jwk.Y).Length);
    }

    [Fact]
    public void O_kid_e_o_thumbprint_da_RFC_7638()
    {
        // Arrange
        WriteKeyFile(NewPrivateKeyPem());

        // Act
        var jwk = Assert.Single(Load().PublicKeys);

        // Assert
        // RFC 7638, 3.2: os membros obrigatórios da chave EC, em ordem alfabética e sem espaços, com SHA-256.
        var canonical = $$"""{"crv":"P-256","kty":"EC","x":"{{jwk.X}}","y":"{{jwk.Y}}"}""";
        Assert.Equal(Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))), jwk.Kid);
    }

    [Fact]
    public void A_mesma_chave_tem_sempre_o_mesmo_kid_e_outra_chave_tem_outro()
    {
        // Arrange
        WriteKeyFile(NewPrivateKeyPem());
        var other = WriteKeyFile(NewPrivateKeyPem(), Path.Combine(Folder, "other.pem"));
        var first = Assert.Single(Load().PublicKeys).Kid;

        // Act
        var again = Assert.Single(Load().PublicKeys).Kid;
        var different = Assert.Single(Load(other).PublicKeys).Kid;

        // Assert
        Assert.Equal(first, again);
        Assert.NotEqual(first, different);
    }

    // A parte privada não sai do tipo

    [Fact]
    public void A_chave_nao_expoe_a_parte_privada()
    {
        // Arrange
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pem = key.ExportPkcs8PrivateKeyPem();
        var secret = key.ExportParameters(true).D!;
        WriteKeyFile(pem);
        var signingKey = BuildProvider().GetRequiredService<SigningKey>();

        // Act
        var exposed = signingKey + JsonSerializer.Serialize(signingKey);

        // Assert
        Assert.DoesNotContain(Base64Url.EncodeToString(secret), exposed);
        Assert.DoesNotContain(Convert.ToBase64String(secret), exposed);
        Assert.DoesNotContain(pem.Split('\n')[1].Trim(), exposed);

        var publicTypes = typeof(SigningKey)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Select(property => property.PropertyType)
            .ToList();
        Assert.Equal([typeof(IReadOnlyList<PublicJwk>)], publicTypes);
        Assert.Empty(typeof(SigningKey).GetFields(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static));
        Assert.DoesNotContain(
            typeof(SigningKey).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static),
            method => typeof(AsymmetricAlgorithm).IsAssignableFrom(method.ReturnType)
                || typeof(SecurityKey).IsAssignableFrom(method.ReturnType));
    }

    private static string RefusedContent(string kind)
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var rsa = RSA.Create(2048);
        var privatePem = ec.ExportPkcs8PrivateKeyPem();
        var publicPem = ec.ExportSubjectPublicKeyInfoPem();

        return kind switch
        {
            "chave pública" => publicPem,
            "RSA em PKCS8" => rsa.ExportPkcs8PrivateKeyPem(),
            "RSA em PKCS1" => rsa.ExportRSAPrivateKeyPem(),
            "curva P-384" => NewPrivateKeyPem(ECCurve.NamedCurves.nistP384),
            "curva secp256k1, também de 256 bits" => NewPrivateKeyPem(ECCurve.CreateFromValue("1.3.132.0.10")),
            "curva brainpoolP256r1, também de 256 bits" => NewPrivateKeyPem(ECCurve.NamedCurves.brainpoolP256r1),
            "chave cifrada" => ec.ExportEncryptedPkcs8PrivateKeyPem(
                "senha-de-teste",
                new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000)),
            "arquivo vazio" => string.Empty,
            "só espaços" => "  \n\n  ",
            "texto que não é PEM" => "isto não é uma chave de assinatura",
            "PEM sem o fim" => privatePem[..privatePem.IndexOf("-----END", StringComparison.Ordinal)],
            "PEM com base64 quebrado" => "-----BEGIN PRIVATE KEY-----\n%%%isto-nao-e-base64%%%\n-----END PRIVATE KEY-----\n",
            "PEM com conteúdo que não é chave" => Pem("PRIVATE KEY", Encoding.UTF8.GetBytes("isto não é uma chave")),
            "chave pública com rótulo de privada" => Pem("PRIVATE KEY", ec.ExportSubjectPublicKeyInfo()),
            "duas chaves privadas" => privatePem + "\n" + NewPrivateKeyPem() + "\n",
            "chave privada seguida da pública" => privatePem + "\n" + publicPem + "\n",
            "bloco EC PARAMETERS antes da chave" =>
                "-----BEGIN EC PARAMETERS-----\nBggqhkjOPQMBBw==\n-----END EC PARAMETERS-----\n"
                + ec.ExportECPrivateKeyPem() + "\n",
            "texto antes do bloco" => "chave do servico\n" + privatePem,
            "chave seguida de um bloco cortado" => privatePem + "\n-----BEGIN PRIVATE KEY-----\nMIGHAgEA\n",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
    }

    private static string Pem(string label, byte[] content) => new(PemEncoding.Write(label, content));

    private static void DenyRead(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var file = new FileInfo(path);
            var security = file.GetAccessControl();
            security.AddAccessRule(new FileSystemAccessRule(
                WindowsIdentity.GetCurrent().User!, FileSystemRights.ReadData, AccessControlType.Deny));
            file.SetAccessControl(security);
        }
        else
        {
            File.SetUnixFileMode(path, UnixFileMode.None);
        }
    }

    // RN-18: a mensagem diz a chave errada e não repete o caminho nem o conteúdo, nem pela exceção de origem.
    private void AssertRefused(Exception? exception, string content = "")
    {
        var refusal = Assert.IsType<SigningKeyException>(exception);
        Assert.Contains("SigningKey:Path", refusal.Message);
        Assert.Null(refusal.InnerException);
        AssertDoesNotRepeat(refusal.ToString(), content);
    }

    private void AssertLogIsClean(string content) =>
        Assert.All(Logs.Entries, entry =>
        {
            AssertDoesNotRepeat(entry.Message, content);
            Assert.Null(entry.Exception);
        });

    private void AssertDoesNotRepeat(string text, string content)
    {
        Assert.DoesNotContain(Path.GetFileName(Folder), text);
        Assert.DoesNotContain("signing.pem", text);

        foreach (var line in content.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.Length >= 8)
            {
                Assert.DoesNotContain(line, text);
            }
        }
    }
}
