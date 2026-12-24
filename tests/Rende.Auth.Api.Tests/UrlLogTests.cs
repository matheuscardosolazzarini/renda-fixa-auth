using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Npgsql;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-20, com os filtros de log de verdade: um processo à parte e a saída inteira dele. A URL pode trazer senha.
public sealed class UrlLogTests(PostgreSqlFixture postgres)
{
    private const string Email = "zq9.pessoa@example.com";
    private const string Password = "zq9-senha-na-url-bem-comprida";
    private const string Query = $"email={Email}&password={Password}";
    private const string SentinelHost = "sentinela.invalid";
    private const string SentinelLog = "does not match an allowed host";

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    public static TheoryData<string> Configurations() =>
    [
        "log padrao", "Trace no geral e ASP.NET em Information", "tudo em Trace", "regra da categoria",
        "regra do provedor", "regra com curinga",
    ];

    [Theory]
    [MemberData(nameof(Configurations))]
    public async Task A_query_string_nao_vai_para_o_log(string configuration)
    {
        // Arrange
        await using var api = new ConfiguredProcess(VariablesFor(configuration));
        await api.InitializeAsync();

        // Act: o GET e o POST de formulário chegam ao serviço; os dois últimos o servidor recusa antes dele.
        var get = await api.SendRawAsync(Raw($"GET /api/auth/login?{Query} HTTP/1.1"));
        var post = await api.SendRawAsync(Raw(
            $"POST /api/auth/login?{Query} HTTP/1.1",
            "Content-Type: application/x-www-form-urlencoded\r\nContent-Length: 3\r\n",
            "a=b"));
        var badTarget = await api.SendRawAsync(Raw($"GET api/auth/login?{Query} HTTP/1.1"));
        var badHeader = await api.SendRawAsync(Raw("GET /health HTTP/1.1", $"Cookie : {Password}\r\n"));
        var log = await SendSentinelAsync(api, HttpVersion.Version11);

        // Assert
        Assert.Equal([405, 415, 400, 400], [get.Status, post.Status, badTarget.Status, badHeader.Status]);
        if (configuration != "log padrao")
        {
            // Prova que o nível pedido valeu para o resto do serviço.
            Assert.Contains("dbug: ", log);
        }

        Assert.DoesNotContain(Email, log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Password, log, StringComparison.OrdinalIgnoreCase);
    }

    // Em HTTP/2 sem TLS, que um proxy pode usar, o servidor registra o caminho recusado numa categoria própria.
    [Theory]
    [InlineData("regra da categoria")]
    [InlineData("tudo em Trace")]
    public async Task A_query_string_nao_vai_para_o_log_nem_em_http2(string configuration)
    {
        // Arrange
        var variables = VariablesFor(configuration);
        variables["Kestrel__EndpointDefaults__Protocols"] = "Http2";
        await using var api = new ConfiguredProcess(variables);
        await api.InitializeAsync();

        // Act: no primeiro fluxo, um caminho sem a barra; no segundo, um pedido que chega ao serviço.
        await SendHttp2Async(api.Port, $"api/auth/login?{Query}", $"/api/auth/login?{Query}");
        var log = await SendSentinelAsync(api, HttpVersion.Version20);

        // Assert
        Assert.Contains("dbug: ", log);
        Assert.DoesNotContain(Email, log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Password, log, StringComparison.OrdinalIgnoreCase);
    }

    // A proteção da URL não pode calar o que a RN-20 manda registrar.
    [Fact]
    public async Task Os_eventos_de_seguranca_saem_no_log_padrao()
    {
        // Arrange
        var database = postgres.CreateDatabase();
        try
        {
            var variables = VariablesFor("log padrao");
            variables["ConnectionStrings__DefaultConnection"] = database;
            variables["Registration__Enabled"] = "true";
            await using var api = new ConfiguredProcess(variables);
            await api.InitializeAsync();
            using var client = new HttpClient(new HttpClientHandler { UseCookies = false })
            {
                BaseAddress = new Uri($"http://127.0.0.1:{api.Port}"),
            };

            async Task<(int Status, string Token)> PostAsync(string action, object? body = null, string? token = null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/auth/{action}");
                request.Content = body is null ? null : JsonContent.Create(body);
                if (token is not null)
                {
                    request.Headers.Add("Cookie", $"__Secure-rende-refresh={token}");
                }

                using var response = await client.SendAsync(request, CancellationToken);
                var cookie = response.Headers.TryGetValues("Set-Cookie", out var values)
                    ? values.Single().Split("; ")[0].Split('=', 2)[1]
                    : string.Empty;

                return ((int)response.StatusCode, cookie);
            }

            var right = new { email = Email, password = Password };
            var wrong = new { email = Email, password = "outra senha bem comprida" };
            var statuses = new List<int>();

            async Task<string> Track(Task<(int Status, string Token)> request)
            {
                var (status, token) = await request;
                statuses.Add(status);
                return token;
            }

            // Act
            var first = await Track(PostAsync("register", right));
            await Track(PostAsync("refresh", token: first));
            await AgeExchangesAsync(database);
            await Track(PostAsync("refresh", token: first));
            var second = await Track(PostAsync("login", right));
            for (var attempt = 0; attempt < 5; attempt++)
            {
                await Track(PostAsync("login", wrong));
            }

            await Track(PostAsync("login", right));
            await Track(PostAsync("logout", token: second));
            var log = await api.WaitForLogAsync("Sa.{1,3}da da conta");

            // Assert
            Assert.Equal([201, 200, 401, 200, 401, 401, 401, 401, 401, 401, 204], statuses);
            // No Windows a saída redirecionada pode vir em outra página de código: cada acento vale de 1 a 3 caracteres.
            const string id = "[0-9a-f-]{36}";
            const string accented = "{1,3}";
            AssertLogged(log, "info", $"Conta {id} criada.");
            AssertLogged(
                log, "warn",
                $"Token de renova.{accented} reapresentado depois da troca: a sess.{accented} da conta {id}");
            AssertLogged(log, "info", $"Login certo na conta {id}.");
            AssertLogged(log, "info", $"Login recusado: senha errada na conta {id}.");
            AssertLogged(log, "warn", $"Conta {id} bloqueada por 5 minutos");
            AssertLogged(log, "info", $"Login recusado: a conta {id} est.{accented} bloqueada.");
            AssertLogged(log, "info", $"Sa.{accented}da da conta {id}.");
            Assert.DoesNotContain(Email, log, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Password, log);
            Assert.DoesNotContain(first, log);
            Assert.DoesNotContain(second, log);
        }
        finally
        {
            postgres.DropDatabase(database);
        }
    }

    // Como se as trocas tivessem acontecido há 11 segundos, fora da janela da RN-10, sem esperar o relógio.
    private static async Task AgeExchangesAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(CancellationToken);
        await using var command = new NpgsqlCommand(
            """UPDATE "REFRESH_TOKENS" SET "EXCHANGED_AT" = "EXCHANGED_AT" - interval '11 seconds'""", connection);
        await command.ExecuteNonQueryAsync(CancellationToken);
    }

    // A linha do nível e da categoria e, logo abaixo, a mensagem.
    private static void AssertLogged(string log, string level, string message) =>
        Assert.Matches($@"(?m)^{level}: Rende\.Auth\.[^\n]*\n\s+{message}", log);

    // Toda regra que um operador pode escrever no ambiente para ver mais detalhe.
    private static Dictionary<string, string> VariablesFor(string configuration)
    {
        const string hosting = "Microsoft.AspNetCore.Hosting.Diagnostics";
        const string badRequests = "Microsoft.AspNetCore.Server.Kestrel.BadRequests";
        const string http2 = "Microsoft.AspNetCore.Server.Kestrel.Http2";

        var variables = new Dictionary<string, string>();
        if (configuration == "log padrao")
        {
            return variables;
        }

        variables["Logging__LogLevel__Default"] = "Trace";
        variables["Logging__LogLevel__Microsoft.AspNetCore"] = "Information";

        switch (configuration)
        {
            case "tudo em Trace":
                variables["Logging__LogLevel__Microsoft.AspNetCore"] = "Trace";
                // O appsettings.json fixa esta categoria em Information.
                variables["Logging__LogLevel__Microsoft.AspNetCore.HostFiltering"] = "Trace";
                break;
            case "regra da categoria":
                foreach (var category in new[] { hosting, badRequests, http2 })
                {
                    variables[$"Logging__LogLevel__{category}"] = "Trace";
                }

                break;
            case "regra do provedor":
                variables["Logging__Console__LogLevel__Default"] = "Trace";
                foreach (var category in new[] { hosting, badRequests, http2 })
                {
                    variables[$"Logging__Console__LogLevel__{category}"] = "Trace";
                }

                break;
            case "regra com curinga":
                // Mais longa que o nome da categoria: ganha da regra escrita com o nome exato.
                variables[$"Logging__Console__LogLevel__{hosting}*"] = "Trace";
                variables[$"Logging__Console__LogLevel__{badRequests}*"] = "Trace";
                break;
        }

        return variables;
    }

    private static byte[] Raw(string requestLine, string extraHeaders = "", string body = "") =>
        Encoding.ASCII.GetBytes(
            $"{requestLine}\r\nHost: localhost\r\n{extraHeaders}Connection: close\r\n\r\n{body}");

    // Um pedido recusado pelo filtro de Host deixa uma linha no log. A escrita é em fila: quando ela aparece, o que foi
    // registrado antes das respostas anteriores já saiu.
    private static async Task<string> SendSentinelAsync(KestrelProcess api, Version version)
    {
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{api.Port}/health")
        {
            Version = version,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };
        request.Headers.Host = SentinelHost;
        using var response = await client.SendAsync(request, CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        return await api.WaitForLogAsync(Regex.Escape(SentinelLog));
    }

    // Os quadros escritos à mão: o HttpClient não manda um caminho sem a barra.
    private static async Task SendHttp2Async(int port, string rejectedPath, string servedPath)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", port, timeout.Token);
        var stream = client.GetStream();

        using var request = new MemoryStream();
        request.Write("PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n"u8);
        request.Write([0, 0, 0, 0x4, 0, 0, 0, 0, 0]);
        WriteHeaders(request, 1, rejectedPath);
        WriteHeaders(request, 3, servedPath);
        await stream.WriteAsync(request.ToArray(), timeout.Token);

        var reset = false;
        var served = false;
        var header = new byte[9];
        while (!reset || !served)
        {
            await stream.ReadExactlyAsync(header, timeout.Token);
            var payload = new byte[(header[0] << 16) | (header[1] << 8) | header[2]];
            await stream.ReadExactlyAsync(payload, timeout.Token);
            var (type, flags, id) = (header[3], header[4], header[8]);

            // RST_STREAM no primeiro fluxo; END_STREAM num DATA ou HEADERS do segundo.
            reset |= type == 0x3 && id == 1;
            served |= type is 0x0 or 0x1 && id == 3 && (flags & 0x1) != 0;
        }
    }

    // GET com o caminho literal, sem indexação nem Huffman (RFC 7541). Os valores cabem em 126 bytes.
    private static void WriteHeaders(Stream stream, byte streamId, string path)
    {
        using var block = new MemoryStream();
        block.Write([0x82, 0x86, 0x04, checked((byte)path.Length)]);
        block.Write(Encoding.ASCII.GetBytes(path));
        block.Write([0x01, 9]);
        block.Write("localhost"u8);

        Assert.InRange(path.Length, 1, 126);
        stream.Write([0, 0, checked((byte)block.Length), 0x1, 0x5, 0, 0, 0, streamId]);
        stream.Write(block.ToArray());
    }

    private sealed class ConfiguredProcess(IReadOnlyDictionary<string, string> variables) : KestrelProcess
    {
        protected override void Configure(ProcessStartInfo startInfo)
        {
            // Só o que o teste pede: a máquina de quem roda não muda o log.
            foreach (var name in startInfo.Environment.Keys
                .Where(name => name.StartsWith("Logging", StringComparison.OrdinalIgnoreCase))
                .ToList())
            {
                startInfo.Environment.Remove(name);
            }

            foreach (var (name, value) in variables)
            {
                startInfo.Environment[name] = value;
            }
        }
    }
}
