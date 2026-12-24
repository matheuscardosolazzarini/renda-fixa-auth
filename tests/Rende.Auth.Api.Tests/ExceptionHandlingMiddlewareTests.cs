using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;
using Rende.Auth.Api.Middleware;

namespace Rende.Auth.Api.Tests;

// O middleware sozinho, para as exceções que o TestServer não provoca.
public sealed class ExceptionHandlingMiddlewareTests
{
    private const string Unreadable = "Não conseguimos ler os dados enviados. Confira e tente de novo.";

    // Faz o papel do pedaço do corpo que a mensagem de uma exceção pode repetir.
    private const string Fragment = "pedaço do corpo";

    [Theory]
    [InlineData(413, 413, "Os dados enviados são grandes demais.")]
    [InlineData(408, 408, "Não foi possível concluir o pedido.")]
    [InlineData(400, 400, Unreadable)]
    [InlineData(431, 400, Unreadable)]
    public async Task Corpo_recusado_pelo_servidor_responde_no_envelope_sem_levar_a_mensagem_ao_log(
        int exceptionStatus, int expectedStatus, string expectedMessage)
    {
        // Arrange
        var exception = new BadHttpRequestException(Fragment, exceptionStatus);

        // Act
        var (context, body, logger) = await InvokeAsync(exception);

        // Assert
        AssertEnvelope(expectedStatus, expectedMessage, context, body);
        AssertLoggedWithoutFragment(logger);
    }

    [Fact]
    public async Task Bytes_que_nao_batem_com_o_charset_dao_400_sem_levar_os_bytes_ao_log()
    {
        // Arrange
        var exception = new DecoderFallbackException(Fragment);

        // Act
        var (context, body, logger) = await InvokeAsync(exception);

        // Assert
        AssertEnvelope(400, Unreadable, context, body);
        AssertLoggedWithoutFragment(logger);
    }

    [Fact]
    public async Task Tamanho_de_pedaco_que_nao_cabe_em_int_da_400()
    {
        // Arrange: o formato em que o Kestrel entrega esse erro de chunked.
        var exception = new IOException(Fragment, new OverflowException());

        // Act
        var (context, body, logger) = await InvokeAsync(exception);

        // Assert
        AssertEnvelope(400, Unreadable, context, body);
        AssertLoggedWithoutFragment(logger);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Outra_excecao_continua_500_e_vai_ao_log_como_erro(bool withInnerException)
    {
        // Arrange
        var exception = new IOException(
            "Falha qualquer de leitura.", withInnerException ? new InvalidOperationException() : null);

        // Act
        var (context, body, logger) = await InvokeAsync(exception);

        // Assert
        AssertEnvelope(500, "Ocorreu um erro interno. Tente novamente mais tarde.", context, body);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal((LogLevel.Error, (Exception)exception), (entry.Level, entry.Exception));
    }

    public static TheoryData<Exception> AbandonedRequests() => new()
    {
        new OperationCanceledException(),
        new TaskCanceledException(),
        new IOException("Conexão derrubada pelo cliente."),
    };

    [Theory]
    [MemberData(nameof(AbandonedRequests))]
    public async Task Pedido_abandonado_pelo_cliente_da_499_sem_corpo_e_sem_log_de_erro(Exception exception)
    {
        // Arrange
        var context = new DefaultHttpContext { RequestAborted = new CancellationToken(canceled: true) };

        // Act
        var (_, body, logger) = await InvokeAsync(exception, context);

        // Assert
        Assert.Equal(499, context.Response.StatusCode);
        Assert.Empty(body);
        Assert.Equal(LogLevel.Information, Assert.Single(logger.Entries).Level);
    }

    [Fact]
    public async Task Cancelamento_que_o_cliente_nao_pediu_continua_500()
    {
        // Arrange
        var exception = new OperationCanceledException();

        // Act
        var (context, body, logger) = await InvokeAsync(exception);

        // Assert
        AssertEnvelope(500, "Ocorreu um erro interno. Tente novamente mais tarde.", context, body);
        Assert.Equal(LogLevel.Error, Assert.Single(logger.Entries).Level);
    }

    [Fact]
    public async Task Com_a_resposta_ja_comecada_nao_muda_o_status_nem_escreve()
    {
        // Arrange
        var context = new DefaultHttpContext();
        context.Features.Set<IHttpResponseFeature>(new StartedResponseFeatureStub());

        // Act
        var (_, body, logger) = await InvokeAsync(new InvalidOperationException(), context);

        // Assert
        Assert.Equal(200, context.Response.StatusCode);
        Assert.Empty(body);
        Assert.Equal(LogLevel.Error, Assert.Single(logger.Entries).Level);
    }

    private static async Task<(HttpContext Context, string Body, LoggerStub Logger)> InvokeAsync(
        Exception exception, HttpContext? context = null)
    {
        var logger = new LoggerStub();
        var middleware = new ExceptionHandlingMiddleware(_ => throw exception, logger);
        context ??= new DefaultHttpContext();
        using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        await middleware.InvokeAsync(context);

        return (context, Encoding.UTF8.GetString(responseBody.ToArray()), logger);
    }

    private static void AssertEnvelope(int expectedStatus, string expectedMessage, HttpContext context, string body)
    {
        Assert.Equal(expectedStatus, context.Response.StatusCode);
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert.Equal(5, root.EnumerateObject().Count());
        Assert.Equal(expectedStatus, root.GetProperty("statusCode").GetInt32());
        Assert.False(root.GetProperty("success").GetBoolean());
        Assert.Equal(expectedMessage, root.GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("data").ValueKind);
        Assert.Empty(root.GetProperty("fields").EnumerateArray());
    }

    private static void AssertLoggedWithoutFragment(LoggerStub logger)
    {
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Null(entry.Exception);
        Assert.DoesNotContain(Fragment, entry.Message);
    }

    private sealed class StartedResponseFeatureStub : HttpResponseFeature
    {
        public override bool HasStarted => true;
    }

    private sealed class LoggerStub : ILogger<ExceptionHandlingMiddleware>
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception), exception));
    }
}
