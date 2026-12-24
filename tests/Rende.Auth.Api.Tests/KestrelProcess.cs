using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Rende.Auth.Api.Tests;

// O serviço num processo de verdade, numa porta que o sistema escolhe: o TestServer não aplica o limite nem a taxa
// mínima do corpo do Kestrel, e não responde como ele a uma exceção. O banco é uma porta fechada.
public class KestrelProcess : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly StringBuilder _output = new();
    private readonly string _keyFolder = Directory.CreateTempSubdirectory("rende-auth-processo-").FullName;
    private Process? _process;

    public int Port { get; private set; }

    public int LogLength
    {
        get
        {
            lock (_output)
            {
                return _output.Length;
            }
        }
    }

    public async ValueTask InitializeAsync()
    {
        var keyPath = Path.Combine(_keyFolder, "signing.pem");
        using (var key = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            await File.WriteAllTextAsync(keyPath, key.ExportPkcs8PrivateKeyPem());
        }

        var apiDirectory = Path.GetDirectoryName(typeof(Program).Assembly.Location)!;
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = apiDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(Path.Combine(apiDirectory, "Rende.Auth.Api.dll"));
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        startInfo.Environment["DOTNET_ENVIRONMENT"] = "Production";
        startInfo.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        startInfo.Environment["ConnectionStrings__DefaultConnection"] =
            "Host=127.0.0.1;Port=1;Database=nenhum;Username=nenhum;Password=nenhum;Timeout=1";
        startInfo.Environment["SigningKey__Path"] = keyPath;
        // Os testes da classe dividem o processo e o IP.
        startInfo.Environment["RateLimiting__LoginsPerMinute"] = "1000";
        // A lista é a do appsettings.json: uma variável da máquina não pode trocá-la.
        startInfo.Environment.Remove("AllowedHosts");
        Configure(startInfo);

        _process = new Process { StartInfo = startInfo };
        _process.OutputDataReceived += (_, e) => Append(e.Data);
        _process.ErrorDataReceived += (_, e) => Append(e.Data);

        try
        {
            _process.Start();
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();

            const string listening = @"Now listening on: http://127\.0\.0\.1:(\d+)";
            var log = await WaitForLogAsync(listening);
            Port = int.Parse(Regex.Match(log, listening).Groups[1].Value, CultureInfo.InvariantCulture);
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    // Só o processo que este objeto abriu.
    public async ValueTask DisposeAsync()
    {
        if (_process is not null)
        {
            try
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync();
            }
            catch (InvalidOperationException)
            {
                // Não chegou a iniciar.
            }

            _process.Dispose();
            _process = null;
            Directory.Delete(_keyFolder, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    public async Task<string> WaitForLogAsync(string pattern, int start = 0)
    {
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            string log;
            lock (_output)
            {
                log = _output.ToString(start, _output.Length - start);
            }

            if (Regex.IsMatch(log, pattern))
            {
                return log;
            }

            if (elapsed.Elapsed > Timeout || _process!.HasExited)
            {
                throw new InvalidOperationException($"O serviço não registrou \"{pattern}\". Saída:\n{log}");
            }

            // Espera a saída do processo chegar, e não um prazo do serviço.
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    // O pedido byte a byte, para mandar o que o HttpClient não deixa.
    public async Task<RawResponse> SendRawAsync(byte[] request)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", Port, timeout.Token);
        var stream = client.GetStream();
        await stream.WriteAsync(request, timeout.Token);

        using var received = new MemoryStream();
        var buffer = new byte[4096];
        // O fim do chunked marca a resposta completa, sem depender de como o servidor fecha a conexão.
        while (!received.ToArray().AsSpan().EndsWith("0\r\n\r\n"u8))
        {
            var read = await stream.ReadAsync(buffer, timeout.Token);
            if (read == 0)
            {
                break;
            }

            received.Write(buffer, 0, read);
        }

        return Parse(received.ToArray());
    }

    protected virtual void Configure(ProcessStartInfo startInfo)
    {
    }

    private static RawResponse Parse(byte[] response)
    {
        var headerEnd = response.AsSpan().IndexOf("\r\n\r\n"u8);
        var lines = Encoding.ASCII.GetString(response, 0, headerEnd).Split("\r\n");
        var status = int.Parse(lines[0].Split(' ')[1], CultureInfo.InvariantCulture);
        var headers = lines.Skip(1)
            .Select(line => line.Split(':', 2))
            .ToLookup(pair => pair[0], pair => pair[1].Trim(), StringComparer.OrdinalIgnoreCase);
        var rest = response.AsSpan(headerEnd + 4);
        if (!headers["Transfer-Encoding"].Contains("chunked"))
        {
            return new RawResponse(status, headers, Encoding.UTF8.GetString(rest));
        }

        using var body = new MemoryStream();
        while (true)
        {
            var lineEnd = rest.IndexOf("\r\n"u8);
            var size = int.Parse(
                Encoding.ASCII.GetString(rest[..lineEnd]), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (size == 0)
            {
                return new RawResponse(status, headers, Encoding.UTF8.GetString(body.ToArray()));
            }

            body.Write(rest.Slice(lineEnd + 2, size));
            rest = rest[(lineEnd + 2 + size + 2)..];
        }
    }

    private void Append(string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (_output)
        {
            _output.Append(line).Append('\n');
        }
    }
}

public sealed record RawResponse(int Status, ILookup<string, string> Headers, string Body);
