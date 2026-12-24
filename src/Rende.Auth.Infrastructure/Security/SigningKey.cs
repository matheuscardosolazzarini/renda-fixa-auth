using System.Buffers.Text;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Rende.Auth.Application.Tokens;

namespace Rende.Auth.Infrastructure.Security;

// A chave que assina os tokens de acesso (RN-17). A parte privada fica no ECDsa, sem membro público que a mostre.
// As recusas não carregam a exceção de origem, que repetiria o caminho (RN-18).
public sealed class SigningKey : IPublicKeySource, IDisposable
{
    private const string P256Oid = "1.2.840.10045.3.1.7";

    private readonly ECDsa _ecdsa;

    private SigningKey(ECDsa ecdsa)
    {
        _ecdsa = ecdsa;

        var point = ecdsa.ExportParameters(includePrivateParameters: false).Q;
        var x = Base64Url.EncodeToString(point.X);
        var y = Base64Url.EncodeToString(point.Y);

        // Calculado da própria chave (RFC 7638): a mesma chave tem sempre o mesmo kid.
        KeyId = Base64Url.EncodeToString(
            new JsonWebKey { Kty = "EC", Crv = "P-256", X = x, Y = y }.ComputeJwkThumbprint());

        PublicKeys = Array.AsReadOnly([new PublicJwk("EC", "P-256", x, y, KeyId, "sig", "ES256")]);

        SecurityKey = new ECDsaSecurityKey(ecdsa)
        {
            KeyId = KeyId,
            // O cache padrão da biblioteca é estático e guardaria o ECDsa depois de ele ser descartado.
            CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false },
        };
    }

    public IReadOnlyList<PublicJwk> PublicKeys { get; }

    internal string KeyId { get; }

    internal SecurityKey SecurityKey { get; }

    public static SigningKey Load(string path, bool generateIfMissing, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw Refusal("não foi informada. Indique o arquivo PEM com a chave privada EC P-256.");
        }

        if (Directory.Exists(path))
        {
            throw Refusal("aponta para uma pasta. Indique o arquivo PEM da chave.");
        }

        if (generateIfMissing && !File.Exists(path))
        {
            Generate(path);
        }

        var key = new SigningKey(Read(path));

        if (generateIfMissing)
        {
            logger.LogWarning(
                "A geração automática da chave de assinatura está ligada (SigningKey:GenerateIfMissing). "
                + "Chave em uso: {Kid}.",
                key.KeyId);
        }

        if (!OperatingSystem.IsWindows()
            && (File.GetUnixFileMode(path) & (UnixFileMode.GroupRead | UnixFileMode.OtherRead)) != 0)
        {
            logger.LogWarning(
                "Outros usuários do sistema podem ler o arquivo de SigningKey:Path. "
                + "Deixe a leitura só para o usuário do serviço.");
        }

        return key;
    }

    public void Dispose() => _ecdsa.Dispose();

    private static SigningKeyException Refusal(string problem) => new($"SigningKey:Path {problem}");

    private static SigningKeyException UnacceptedContent() =>
        Refusal(
            "não tem uma chave aceita. O arquivo precisa ter um único bloco PEM, com uma chave privada EC P-256 "
            + "sem senha, e mais nada.");

    private static ECDsa Read(string path)
    {
        string content;
        try
        {
            // Com FileShare.Delete: no Windows, a instância que acabou de dar o nome final ao arquivo ainda o segura por um
            // instante, e a leitura de quem perdeu a disputa falharia.
            using var reader = new StreamReader(
                new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
            content = reader.ReadToEnd();
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            throw Refusal(
                "aponta para um arquivo que não existe ou que o serviço não alcança. "
                + "Coloque nele uma chave privada EC P-256 em PEM.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException
            or ArgumentException or NotSupportedException)
        {
            throw Refusal(
                "aponta para um arquivo que o serviço não consegue ler. Confira a permissão e o dono do arquivo.");
        }

        if (!IsSinglePrivateKeyBlock(content))
        {
            throw UnacceptedContent();
        }

        var ecdsa = ECDsa.Create();
        try
        {
            ecdsa.ImportFromPem(content);

            // O tamanho não basta: secp256k1 e brainpoolP256r1 também têm 256 bits.
            var curve = ecdsa.ExportParameters(includePrivateParameters: false).Curve;
            if (curve.IsNamed && curve.Oid.Value == P256Oid)
            {
                return ecdsa;
            }
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException
            or NotSupportedException)
        {
            // Cai na recusa abaixo.
        }

        ecdsa.Dispose();
        throw UnacceptedContent();
    }

    // Mais restrito que o ImportFromPem, que ignora o texto em volta e os blocos que não conhece: um arquivo com
    // qualquer coisa além da chave é recusado. O rótulo garante que ela é privada.
    private static bool IsSinglePrivateKeyBlock(ReadOnlySpan<char> content)
    {
        if (!PemEncoding.TryFind(content, out var fields))
        {
            return false;
        }

        var (start, length) = fields.Location.GetOffsetAndLength(content.Length);

        return content[fields.Label] is "PRIVATE KEY" or "EC PRIVATE KEY"
            && content[..start].IsWhiteSpace()
            && content[(start + length)..].IsWhiteSpace();
    }

    // Grava num temporário que só o dono lê e só então dá o nome final, sem sobrescrever: quem lê o caminho não vê
    // arquivo pela metade, e entre duas instâncias vale a chave de quem chegou primeiro. A pasta não é criada.
    private static void Generate(string path)
    {
        string? temporary = null;
        try
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
            temporary = Path.Combine(folder, $"{Path.GetRandomFileName()}.tmp");

            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                // Na criação, e não depois: não há instante em que outro usuário consiga abrir o arquivo.
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            using (var stream = new FileStream(temporary, options))
            {
                stream.Write(Encoding.ASCII.GetBytes(key.ExportPkcs8PrivateKeyPem()));
                // Sem isso, uma queda poderia deixar o nome final num arquivo vazio, que nunca é sobrescrito.
                stream.Flush(flushToDisk: true);
            }

            GiveFinalName(temporary, path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && File.Exists(path))
        {
            // Outra instância chegou antes: vale a chave dela.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException
            or ArgumentException or NotSupportedException)
        {
            throw Refusal(
                "não tem chave e o serviço não conseguiu gerar uma. "
                + "Confira se a pasta existe e se o serviço pode gravar nela.");
        }
        finally
        {
            // No Windows a troca de nome já o consumiu; fora dele, o link deixa os dois nomes.
            if (temporary is not null && File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    // Fora do Windows, o File.Move confere se o destino existe e só depois chama rename, que substitui: duas instâncias
    // ficavam com chaves diferentes. O link(2) falha se o nome já existe, num passo só. Num sistema de arquivos sem
    // link, a geração falha, em vez de arriscar sobrescrever.
    private static void GiveFinalName(string temporary, string path)
    {
        if (OperatingSystem.IsWindows())
        {
            File.Move(temporary, path);
        }
        else if (CreateHardLink(temporary, path) != 0)
        {
            throw new IOException("Não foi possível dar o nome final à chave gerada.");
        }
    }

    [DllImport("libc", EntryPoint = "link")]
    private static extern int CreateHardLink(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string existingPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath);
}
