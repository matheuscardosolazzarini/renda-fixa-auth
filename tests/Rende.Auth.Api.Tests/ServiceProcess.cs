using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Rende.Auth.Api.Tests;

// Uma partida num processo à parte, para ver o código de saída e as duas saídas. Usa o executável já compilado. Só
// devolve quando o processo termina ou começa a escutar: uma partida que deveria ser recusada não prende o teste.
public sealed partial class ServiceProcess : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // O que a máquina de quem roda o teste poderia passar ao serviço sem o teste pedir.
    private static readonly string[] ConfigurationPrefixes =
    [
        "ASPNETCORE_", "DOTNET_ENVIRONMENT", "AllowedHosts", "ConnectionStrings", "DemoUser", "ForwardedHeaders",
        "Jwt", "Logging", "RateLimiting", "Registration", "SigningKey",
    ];

    private readonly Process _process;
    private readonly StringBuilder _output = new();
    private readonly StringBuilder _error = new();
    private Task _reading = Task.CompletedTask;

    private ServiceProcess(Process process) => _process = process;

    public static string ApiDirectory => Path.GetDirectoryName(typeof(Program).Assembly.Location)!;

    // Null quando o serviço chegou a escutar.
    public int? ExitCode { get; private set; }

    public int Port { get; private set; }

    public string Output => Read(_output);

    public string Error => Read(_error);

    public string Everything => Output + Error;

    // A configuração vai por linha de comando, que passa por cima do appsettings.json e leva um valor vazio igual em
    // todo sistema.
    public static async Task<ServiceProcess> StartAsync(
        IEnumerable<KeyValuePair<string, string>> settings,
        string environment = "Production",
        string? workingDirectory = null,
        string? apiDirectory = null)
    {
        apiDirectory ??= ApiDirectory;
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory ?? apiDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(Path.Combine(apiDirectory, "Rende.Auth.Api.dll"));
        foreach (var (key, value) in settings)
        {
            startInfo.ArgumentList.Add($"--{key}={value}");
        }

        foreach (var name in startInfo.Environment.Keys.ToList())
        {
            if (ConfigurationPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                startInfo.Environment.Remove(name);
            }
        }

        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = environment;
        startInfo.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";

        var service = new ServiceProcess(new Process { StartInfo = startInfo });
        await service.RunUntilSettledAsync();

        return service;
    }

    // Só o processo que este objeto abriu.
    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync();
        }

        await _reading;
        _process.Dispose();
    }

    private async Task RunUntilSettledAsync()
    {
        var listening = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        _process.Start();
        _reading = Task.WhenAll(
            ReadLinesAsync(_process.StandardOutput.BaseStream, _output, line =>
            {
                if (ListeningLine().Match(line) is { Success: true } match)
                {
                    listening.TrySetResult(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture));
                }
            }),
            ReadLinesAsync(_process.StandardError.BaseStream, _error, _ => { }));

        var exited = _process.WaitForExitAsync();
        var first = await Task.WhenAny(listening.Task, exited, Task.Delay(Timeout));

        if (first == listening.Task)
        {
            Port = await listening.Task;
        }
        else if (first == exited)
        {
            await _reading;
            ExitCode = _process.ExitCode;
        }
        else
        {
            await DisposeAsync();
            throw new InvalidOperationException($"O serviço não terminou nem escutou. Saída:\n{Everything}");
        }
    }

    // No Windows, um processo com a saída redirecionada escreve na página de código do console dele, que pode não ser a
    // de quem o abriu: cada linha que não é UTF-8 válido é lida pela página de código OEM.
    private static async Task ReadLinesAsync(Stream stream, StringBuilder text, Action<string> onLine)
    {
        using var line = new MemoryStream();
        var buffer = new byte[4096];
        int read;

        while ((read = await stream.ReadAsync(buffer)) > 0)
        {
            for (var index = 0; index < read; index++)
            {
                if (buffer[index] == '\n')
                {
                    Flush();
                }
                else
                {
                    line.WriteByte(buffer[index]);
                }
            }
        }

        if (line.Length > 0)
        {
            Flush();
        }

        void Flush()
        {
            var decoded = Decode(line.ToArray()).TrimEnd('\r');
            line.SetLength(0);

            lock (text)
            {
                text.Append(decoded).Append('\n');
            }

            onLine(decoded);
        }
    }

    private static string Decode(byte[] bytes)
    {
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return CodePagesEncodingProvider.Instance
                .GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage)!
                .GetString(bytes);
        }
    }

    private static string Read(StringBuilder text)
    {
        lock (text)
        {
            return text.ToString();
        }
    }

    [GeneratedRegex(@"Now listening on: http://127\.0\.0\.1:(\d+)")]
    private static partial Regex ListeningLine();
}
