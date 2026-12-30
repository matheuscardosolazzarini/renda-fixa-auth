using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Rende.Auth.Api.Tests;

// RN-15 e o limite de corpo, com o servidor de verdade e a configuração do appsettings.json.
public sealed class KestrelTests(KestrelTests.TracedProcess api, KestrelTests.VerboseProcess verbose)
    : IClassFixture<KestrelTests.TracedProcess>, IClassFixture<KestrelTests.VerboseProcess>
{
    private const string TooLarge = "Os dados enviados são grandes demais.";
    private const string Unreadable = "Não conseguimos ler os dados enviados. Confira e tente de novo.";
    private const string InternalError = "Ocorreu um erro interno. Tente novamente mais tarde.";
    private const string BadEmail = "Confira o e-mail: ele precisa ser parecido com nome@exemplo.com.";
    private const string Secret = "tZq9-segredo-da-pessoa";

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Corpo_de_16384_bytes_e_lido()
    {
        // Arrange
        var request = Post("login", "no-limite", "Content-Length: 16384\r\n", BodyWith(16_384));

        // Act
        var response = await api.SendRawAsync(request);

        // Assert: o e-mail enorme chegou inteiro à regra, que o recusa.
        Assert.Equal(400, response.Status);
        Assert.Equal(Envelope(400, BadEmail, "\"email\""), response.Body);
    }

    [Theory]
    [InlineData("login")]
    [InlineData("register")]
    public async Task Corpo_de_16385_bytes_da_413(string action)
    {
        // Arrange: só o cabeçalho; se o corpo continuasse indo, a conexão poderia fechar antes da leitura da resposta.
        var request = Post(action, $"um-acima-{action}", "Content-Length: 16385\r\n", string.Empty);

        // Act + Assert
        await AssertRejectedAsync(request, $"um-acima-{action}", 413, TooLarge);
    }

    [Fact]
    public async Task Corpo_de_16385_bytes_na_troca_de_senha_da_413()
    {
        // Arrange
        var request = Post("change-password", "um-acima-troca", "Content-Length: 16385\r\n", string.Empty);

        // Act + Assert
        await AssertRejectedAsync(request, "um-acima-troca", 413, TooLarge);
    }

    [Theory]
    [InlineData("grande", "Content-Length: 31000000\r\n", "", 413, TooLarge)]
    // Em chunked o Kestrel conta também a marcação dos pedaços.
    [InlineData("pedaco-estoura", "Transfer-Encoding: chunked\r\n", "4001\r\n", 413, TooLarge)]
    [InlineData("parado", "Content-Length: 500\r\n", "{\"email\":\"a", 408, "Não foi possível concluir o pedido.")]
    [InlineData("chunked", "Transfer-Encoding: chunked\r\n", "ZZ\r\n{}\r\n0\r\n\r\n", 400, Unreadable)]
    [InlineData("pedaco", "Transfer-Encoding: chunked\r\n", "80000000\r\n{}\r\n0\r\n\r\n", 400, Unreadable)]
    public async Task Corpo_que_o_servidor_recusa_responde_no_envelope_com_no_store(
        string testCase, string lengthHeader, string body, int status, string message)
    {
        // Arrange
        if (testCase == "pedaco-estoura")
        {
            body += new string('a', 0x4001) + "\r\n0\r\n\r\n";
        }

        var request = Post("login", testCase, lengthHeader, body);

        // Act + Assert
        await AssertRejectedAsync(request, testCase, status, message);
    }

    [Theory]
    [InlineData("login", null, """{"email":"pessoa@example.com","password":"cavalo bateria grampo azul"}""")]
    [InlineData("refresh", "um-token-qualquer", "")]
    public async Task Excecao_no_servidor_de_verdade_responde_500_no_envelope_com_no_store(
        string action, string? token, string body)
    {
        // Arrange
        var cookie = token is null ? string.Empty : $"Cookie: __Secure-rende-refresh={token}\r\n";
        var testCase = $"quebrado-{action}";
        var request = Post(
            action, testCase, $"{cookie}Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n", body);
        var logStart = api.LogLength;

        // Act
        var response = await api.SendRawAsync(request);
        var log = await WaitForEndOfRequestAsync(api, testCase, logStart);

        // Assert
        Assert.Equal(500, response.Status);
        Assert.Equal(Envelope(500, InternalError), response.Body);
        Assert.Equal("no-store", Assert.Single(response.Headers["Cache-Control"]));
        Assert.Contains("fail: Rende.Auth.Api.Middleware.ExceptionHandlingMiddleware", log);
        // O Kestrel não chegou a ver a exceção.
        Assert.DoesNotContain("An unhandled exception was thrown by the application", log);
    }

    [Theory]
    [InlineData("fechou", false)]
    [InlineData("derrubou", true)]
    public async Task Cliente_que_desiste_no_meio_do_corpo_nao_vira_erro_no_log(string testCase, bool reset)
    {
        // Arrange
        var request = Post("login", testCase, "Content-Length: 500\r\n", "{\"email\":\"a");
        var logStart = api.LogLength;
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", api.Port, CancellationToken);
        await client.GetStream().WriteAsync(request, CancellationToken);
        await api.WaitForLogAsync($@"Executing endpoint .*Login", logStart);

        // Act
        if (reset)
        {
            // Sem espera para enviar, o fechamento derruba a conexão em vez de encerrá-la.
            client.LingerState = new LingerOption(true, 0);
        }

        client.Close();
        var log = await WaitForEndOfRequestAsync(api, testCase, logStart);

        // Assert
        Assert.DoesNotContain("fail:", log);
    }

    [Theory]
    [InlineData("localhost:8081")]
    [InlineData("127.0.0.1:18081")]
    [InlineData("[::1]:8081")]
    [InlineData("auth:8081")]
    public async Task Host_da_lista_e_aceito_com_qualquer_porta(string host)
    {
        // Arrange
        using var client = new HttpClient();
        using var request = RequestWithHost("/health", host);

        // Act
        using var response = await client.SendAsync(request, CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("exemplo.invalid", "/health")]
    [InlineData("exemplo.invalid:8081", "/api/auth/login")]
    [InlineData("192.0.2.10", "/.well-known/jwks.json")]
    [InlineData("auth.exemplo.invalid", "/nao-existe")]
    public async Task Host_de_fora_da_lista_da_400_sem_corpo_e_o_motivo_vai_para_o_log(string host, string path)
    {
        // Arrange
        using var client = new HttpClient();
        using var request = RequestWithHost(path, host);
        var logStart = api.LogLength;

        // Act
        using var response = await client.SendAsync(request, CancellationToken);
        var body = await response.Content.ReadAsStringAsync(CancellationToken);
        await api.WaitForLogAsync(
            $@"The host '{Regex.Escape(host.Split(':')[0])}(:\d+)?' does not match an allowed host", logStart);

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(body);
    }

    // No nível mais detalhado aparecem também os logs do próprio servidor.
    [Theory]
    [InlineData("sem-aspas", "application/json", "{\"password\":" + Secret + "}")]
    [InlineData("sem-fim", "application/json", "{\"password\":\"" + Secret)]
    [InlineData("nome", "application/json", "{\"" + Secret + "\": }")]
    [InlineData("charset", "application/json; charset=utf-16", "{\"password\":\"" + Secret + "\"}x")]
    public async Task Corpo_ilegivel_nao_leva_a_senha_ao_log_do_servidor_nem_em_trace(
        string testCase, string contentType, string body)
    {
        // Arrange
        var request = Encoding.UTF8.GetBytes(
            $"POST /api/auth/login HTTP/1.1\r\nHost: localhost\r\nContent-Type: {contentType}\r\n"
            + $"{TraceHeader(testCase)}Content-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
        var logStart = verbose.LogLength;

        // Act
        var response = await verbose.SendRawAsync(request);
        var log = await WaitForEndOfRequestAsync(verbose, testCase, logStart);

        // Assert
        Assert.Equal(400, response.Status);
        Assert.Contains("dbug: ", log);
        Assert.DoesNotContain("Zq9", log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("segredo", log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Unable to translate", log);
    }

    private static byte[] Post(string action, string testCase, string extraHeaders, string body) =>
        Encoding.ASCII.GetBytes(
            $"POST /api/auth/{action} HTTP/1.1\r\nHost: localhost\r\n{TraceHeader(testCase)}"
            + $"Content-Type: application/json\r\n{extraHeaders}Connection: close\r\n\r\n{body}");

    private static string TraceIdOf(string testCase) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(testCase)))[..32];

    private static string TraceHeader(string testCase) =>
        $"traceparent: 00-{TraceIdOf(testCase)}-00f067aa0ba902b7-01\r\n";

    // A linha que fecha o pedido tem a URL e não sai mais (RN-20). O fim é o fechamento da conexão dele, achada pelo
    // TraceId que o pedido mandou e que o escopo do log repete.
    private static async Task<string> WaitForEndOfRequestAsync(KestrelProcess process, string testCase, int logStart)
    {
        var scope = $@"TraceId:{TraceIdOf(testCase)}[^\n]*ConnectionId:(\w+)";
        var connection = Regex.Match(await process.WaitForLogAsync(scope, logStart), scope).Groups[1].Value;

        return await process.WaitForLogAsync($@"Connection id ""{connection}"" stopped", logStart);
    }

    // JSON com o tamanho pedido: um e-mail enorme, que a regra recusa antes do banco.
    private static string BodyWith(int bytes)
    {
        const string start = "{\"password\":\"x\",\"email\":\"";
        const string end = "\"}";

        return start + new string('a', bytes - start.Length - end.Length) + end;
    }

    private static string Envelope(int status, string message, string fields = "") =>
        $$"""{"statusCode":{{status}},"success":false,"message":"{{message}}","data":null,"fields":[{{fields}}]}""";

    private async Task AssertRejectedAsync(byte[] request, string testCase, int status, string message)
    {
        // A saída do processo é compartilhada pelos casos: interessa só o que vier deste pedido.
        var logStart = api.LogLength;

        var response = await api.SendRawAsync(request);
        var log = await WaitForEndOfRequestAsync(api, testCase, logStart);

        Assert.Equal(status, response.Status);
        Assert.Equal(Envelope(status, message), response.Body);
        Assert.Equal("no-store", Assert.Single(response.Headers["Cache-Control"]));
        Assert.DoesNotContain("fail:", log);
        Assert.Contains("info: Rende.Auth.Api.Middleware.ExceptionHandlingMiddleware", log);
    }

    private HttpRequestMessage RequestWithHost(string path, string host)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{api.Port}{path}");
        request.Headers.Host = host;

        return request;
    }

    // Os logs do framework que o appsettings.json cala, mais os escopos e o fechamento da conexão.
    public class TracedProcess : KestrelProcess
    {
        protected override void Configure(ProcessStartInfo startInfo)
        {
            startInfo.Environment["Logging__Console__IncludeScopes"] = "true";
            startInfo.Environment["Logging__LogLevel__Microsoft.AspNetCore"] = "Information";
            startInfo.Environment["Logging__LogLevel__Microsoft.AspNetCore.Server.Kestrel.Connections"] = "Debug";
        }
    }

    public sealed class VerboseProcess : TracedProcess
    {
        protected override void Configure(ProcessStartInfo startInfo)
        {
            base.Configure(startInfo);
            startInfo.Environment["Logging__LogLevel__Default"] = "Trace";
            startInfo.Environment["Logging__LogLevel__Microsoft.AspNetCore"] = "Trace";
            startInfo.Environment.Remove("Logging__LogLevel__Microsoft.AspNetCore.Server.Kestrel.Connections");
        }
    }
}
