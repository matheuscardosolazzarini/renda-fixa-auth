namespace Rende.Auth.Application.Passwords;

// Lista de senhas comuns embutida (RN-02). Nunca é vazia: sem senha nenhuma para comparar, a leitura falha, em vez
// de deixar tudo passar.
public sealed class CommonPasswords
{
    private const string ResourceName = "Rende.Auth.Application.Passwords.common-passwords.txt";

    private readonly HashSet<string> _passwords;

    private CommonPasswords(HashSet<string> passwords) => _passwords = passwords;

    public int Count => _passwords.Count;

    public static CommonPasswords Load()
    {
        using var content = typeof(CommonPasswords).Assembly.GetManifestResourceStream(ResourceName);

        return Read(content);
    }

    public static CommonPasswords Read(Stream? content)
    {
        if (content is null)
        {
            throw new InvalidOperationException("A lista de senhas comuns não está embutida no serviço.");
        }

        var passwords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var reader = new StreamReader(content);

        while (reader.ReadLine() is { } line)
        {
            // As linhas com # são o aviso de licença. A senha não é aparada: o espaço faz parte dela.
            if (line.Length > 0 && !line.StartsWith('#'))
            {
                passwords.Add(line);
            }
        }

        if (passwords.Count == 0)
        {
            throw new InvalidOperationException("A lista de senhas comuns está vazia.");
        }

        return new CommonPasswords(passwords);
    }

    public bool Contains(string password) => _passwords.Contains(password);
}
