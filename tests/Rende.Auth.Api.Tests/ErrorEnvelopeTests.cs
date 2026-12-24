using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rende.Auth.Application.Common;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.UseCases;
using Rende.Auth.Domain.Common;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-15: os erros que nascem no framework saem no mesmo envelope dos demais. O 408, o 413 e o 500 do servidor de
// verdade estão nos testes de processo real.
public sealed class ErrorEnvelopeTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    private const string Unreadable = "Não conseguimos ler os dados enviados. Confira e tente de novo.";
    private const string Unsupported = "Não reconhecemos o formato dos dados enviados.";
    private const string InternalError = "Ocorreu um erro interno. Tente novamente mais tarde.";
    private const string BadEmail = "Confira o e-mail: o valor enviado não é válido.";
    private const string BadPassword = "Confira a senha: o valor enviado não é válido.";

    [Theory]
    [InlineData("GET", "/nao-existe", 404, "Não encontramos o que você procura.")]
    [InlineData("GET", "/api/auth/nao-existe", 404, "Não encontramos o que você procura.")]
    [InlineData("POST", "/api/auth", 404, "Não encontramos o que você procura.")]
    [InlineData("GET", "/api/auth/login", 405, "Esta operação não está disponível.")]
    [InlineData("DELETE", "/api/auth/logout", 405, "Esta operação não está disponível.")]
    [InlineData("POST", "/health", 405, "Esta operação não está disponível.")]
    [InlineData("POST", "/.well-known/jwks.json", 405, "Esta operação não está disponível.")]
    public async Task Rota_ou_metodo_que_nao_existe_responde_no_envelope(
        string method, string path, int statusCode, string message)
    {
        // Arrange
        var verb = new HttpMethod(method);

        // Act
        var response = await SendAsync(verb, path);

        // Assert
        await AssertRefusalAsync(response, statusCode, message);
    }

    [Theory]
    [InlineData("login", "text/plain")]
    [InlineData("login", "application/problem+json")]
    [InlineData("login", null)]
    [InlineData("login", "application/json; charset=")]
    [InlineData("login", "application/json; x=")]
    [InlineData("login", "application/json; charset=xyz")]
    [InlineData("register", "multipart/form-data; boundary=a")]
    [InlineData("register", "application/problem+json")]
    [InlineData("register", "application/json; charset=")]
    public async Task Content_type_recusado_responde_415_no_envelope(string action, string? contentType)
    {
        // Arrange
        var content = Body("""{"email":"pessoa@example.com","password":"cavalo bateria grampo azul"}""", contentType);

        // Act
        var response = await SendAsync(HttpMethod.Post, $"/api/auth/{action}", content);

        // Assert
        await AssertRefusalAsync(response, 415, Unsupported);
        Assert.Empty(SetCookies(response));
        Assert.Equal(0, await CountAccountsAsync());
    }

    public static TheoryData<string, string, string, string[]> UnreadableBodies()
    {
        var data = new TheoryData<string, string, string, string[]>();
        (string Body, string Message, string[] Fields)[] cases =
        [
            ("", Unreadable, []),
            (" ", Unreadable, []),
            ("null", Unreadable, []),
            ("[]", Unreadable, []),
            ("[{\"email\":\"pessoa@example.com\"}]", Unreadable, []),
            ("\"texto\"", Unreadable, []),
            ("1", Unreadable, []),
            ("{", Unreadable, []),
            ("{}}", Unreadable, []),
            ("{\"email\":1}", BadEmail, ["email"]),
            ("{\"Email\":true}", BadEmail, ["email"]),
            ("{\"password\":{}}", BadPassword, ["password"]),
            ("{\"password\":[\"cavalo bateria grampo azul\"]}", BadPassword, ["password"]),
            // Surrogate solto, alto e baixo: não é texto, e não pode virar 500 nem chegar ao hash.
            ("{\"email\":\"pessoa@example.com\",\"password\":\"\\ud800 cavalo bateria grampo\"}", BadPassword, ["password"]),
            ("{\"email\":\"pessoa@example.com\",\"password\":\"cavalo bateria grampo \\udc00\"}", BadPassword, ["password"]),
            ("{\"email\":\"\\ud800@example.com\"}", BadEmail, ["email"]),
            // Byte nulo cru dentro do texto.
            ("{\"email\":\"pessoa\0@example.com\"}", BadEmail, ["email"]),
        ];

        foreach (var action in new[] { "register", "login" })
        {
            foreach (var (body, message, fields) in cases)
            {
                data.Add(action, body, message, fields);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(UnreadableBodies))]
    public async Task Corpo_que_nao_da_para_ler_responde_400_no_envelope(
        string action, string body, string message, string[] fields)
    {
        // Arrange
        var content = Body(body, "application/json");

        // Act
        var response = await SendAsync(HttpMethod.Post, $"/api/auth/{action}", content);

        // Assert
        await AssertRefusalAsync(response, 400, message, fields);
        Assert.Empty(SetCookies(response));
        Assert.Equal(0, await CountAccountsAsync());
    }

    [Theory]
    [InlineData("register")]
    [InlineData("login")]
    public async Task Bytes_que_nao_batem_com_o_charset_respondem_400_no_envelope(string action)
    {
        // Arrange: 3 bytes, número ímpar, que o UTF-16 não consegue ler.
        var content = Body("{ }", "application/json; charset=utf-16");

        // Act
        var response = await SendAsync(HttpMethod.Post, $"/api/auth/{action}", content);

        // Assert
        await AssertRefusalAsync(response, 400, Unreadable);
    }

    // Um cliente que manda Latin-1 sem dizer, ou um surrogate codificado em bytes.
    [Theory]
    [InlineData("register", new byte[] { 0xE9 })]
    [InlineData("login", new byte[] { 0xE9 })]
    [InlineData("register", new byte[] { 0xED, 0xA0, 0x80 })]
    [InlineData("login", new byte[] { 0xC0, 0x80 })]
    public async Task Bytes_que_nao_sao_utf8_respondem_400_no_envelope(string action, byte[] invalid)
    {
        // Arrange
        var content = new ByteArrayContent(
        [
            .. "{\"email\":\"pessoa@example.com\",\"password\":\"cavalo bateria grampo "u8,
            .. invalid,
            .. "\"}"u8,
        ]);
        content.Headers.TryAddWithoutValidation("Content-Type", "application/json");

        // Act
        var response = await SendAsync(HttpMethod.Post, $"/api/auth/{action}", content);

        // Assert
        await AssertRefusalAsync(response, 400, BadPassword, "password");
        Assert.Equal(0, await CountAccountsAsync());
    }

    [Theory]
    [InlineData("{}", "Informe o e-mail.", "email")]
    [InlineData("{\"email\":null,\"password\":null}", "Informe o e-mail.", "email")]
    [InlineData(
        "{\"email\":\"pessoa\\u0000@example.com\",\"password\":\"cavalo bateria grampo azul\"}",
        "Confira o e-mail: ele precisa ser parecido com nome@exemplo.com.", "email")]
    public async Task Corpo_legivel_mas_sem_os_dados_responde_400_com_o_texto_da_regra(
        string body, string message, string field)
    {
        // Arrange
        var content = Body(body, "application/json");

        // Act
        var response = await SendAsync(HttpMethod.Post, "/api/auth/login", content);

        // Assert
        await AssertRefusalAsync(response, 400, message, field);
    }

    // \u0000 escapado é um caractere como outro na senha: nem 500, nem corte no meio dela.
    [Fact]
    public async Task Caractere_nulo_escapado_na_senha_faz_parte_dela()
    {
        // Arrange
        const string password = "cavalo bateria\0grampo azul";
        Assert.Equal(201, (int)(await RegisterAsync(password: password)).StatusCode);

        // Act
        var cut = await LoginAsync(password: "cavalo bateria");
        var whole = await LoginAsync(password: password);

        // Assert
        Assert.Equal(401, (int)cut.StatusCode);
        Assert.Equal(200, (int)whole.StatusCode);
    }

    // Como na API: campo que o serviço não conhece é ignorado.
    [Theory]
    [InlineData("register", 201)]
    [InlineData("login", 401)]
    public async Task Campo_a_mais_e_ignorado(string action, int statusCode)
    {
        // Arrange
        var content = Body(
            """{"email":"pessoa@example.com","password":"cavalo bateria grampo azul","admin":true}""",
            "application/json");

        // Act
        var response = await SendAsync(HttpMethod.Post, $"/api/auth/{action}", content);

        // Assert
        Assert.Equal(statusCode, (int)response.StatusCode);
    }

    [Fact]
    public async Task Excecao_nao_tratada_responde_500_no_envelope_e_vai_ao_log_como_erro()
    {
        // Arrange
        ConfigureServices = services => services.AddSingleton<ILoginUseCase, ThrowingLoginUseCaseStub>();

        // Act
        var response = await LoginAsync();

        // Assert
        await AssertRefusalAsync(response, 500, InternalError);
        var text = await response.Content.ReadAsStringAsync(CancellationToken);
        Assert.DoesNotContain(ThrowingLoginUseCaseStub.Detail, text);
        Assert.Contains(Logs.Entries, entry =>
            entry.Level == LogLevel.Error
            && entry.Category == "Rende.Auth.Api.Middleware.ExceptionHandlingMiddleware"
            && entry.Everything.Contains(ThrowingLoginUseCaseStub.Detail));
    }

    [Fact]
    public async Task Excecao_de_dominio_que_escapa_do_caso_de_uso_responde_400_no_envelope()
    {
        // Arrange
        ConfigureServices = services => services.AddSingleton<ILoginUseCase, DomainExceptionLoginUseCaseStub>();

        // Act
        var response = await LoginAsync();

        // Assert
        await AssertRefusalAsync(response, 400, "Regra quebrada no teste.", "email");
    }

    [Fact]
    public async Task O_detalhe_tecnico_da_resposta_vai_so_para_o_log()
    {
        // Arrange
        ConfigureServices = services => services.AddSingleton<ILoginUseCase, LogDetailLoginUseCaseStub>();

        // Act
        var response = await LoginAsync();

        // Assert
        await AssertRefusalAsync(response, 400, "Recusa do teste.");
        Assert.DoesNotContain("detalhe só do log", await response.Content.ReadAsStringAsync(CancellationToken));
        Assert.Contains(Logs.Entries, entry =>
            entry.Level == LogLevel.Information
            && entry.Category == "Rende.Auth.Api.Errors.ErrorDetailLoggingFilter"
            && entry.Message.Contains("detalhe só do log"));
    }

    private static ByteArrayContent Body(string body, string? contentType)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));

        if (contentType is not null)
        {
            content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        }

        return content;
    }

    private sealed class ThrowingLoginUseCaseStub : ILoginUseCase
    {
        public const string Detail = "Detalhe interno que não pode vazar.";

        public Task<ApiResponse<AuthResult>> ExecuteAsync(LoginRequest request, string? refreshToken) =>
            throw new InvalidOperationException(Detail);
    }

    private sealed class DomainExceptionLoginUseCaseStub : ILoginUseCase
    {
        public Task<ApiResponse<AuthResult>> ExecuteAsync(LoginRequest request, string? refreshToken) =>
            throw new DomainException("Regra quebrada no teste.", fields: ["email"]);
    }

    private sealed class LogDetailLoginUseCaseStub : ILoginUseCase
    {
        public Task<ApiResponse<AuthResult>> ExecuteAsync(LoginRequest request, string? refreshToken) =>
            Task.FromResult(ApiResponse<AuthResult>.BadRequest("Recusa do teste.", "detalhe só do log"));
    }
}
