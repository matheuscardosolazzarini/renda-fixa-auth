using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Rende.Auth.Application.Common;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.UseCases;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// O que vale para a resposta em qualquer rota: no-store (RN-15), /health e a falta de CORS.
public sealed class HttpSurfaceTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    [Theory]
    [InlineData("POST", "/api/auth/register", """{"email":"pessoa@example.com","password":"cavalo bateria grampo azul"}""", 201)]
    [InlineData("POST", "/api/auth/register", """{"email":"pessoa@example.com","password":"curta"}""", 400)]
    [InlineData("POST", "/api/auth/login", """{"email":"ninguem@example.com","password":"cavalo bateria grampo azul"}""", 401)]
    [InlineData("POST", "/api/auth/login", "{", 400)]
    [InlineData("POST", "/API/Auth/Login", "{", 400)]
    [InlineData("POST", "/api/auth/refresh", null, 401)]
    [InlineData("POST", "/api/auth/logout", null, 204)]
    [InlineData("GET", "/api/auth/login", null, 405)]
    [InlineData("GET", "/api/auth/nao-existe", null, 404)]
    [InlineData("GET", "/API/AUTH/nao-existe", null, 404)]
    [InlineData("GET", "/api/auth", null, 404)]
    [InlineData("POST", "/api/auth/login", null, 415)]
    public async Task Toda_resposta_de_api_auth_leva_no_store(string method, string path, string? json, int statusCode)
    {
        // Arrange
        var content = json is null ? null : new StringContent(json, Encoding.UTF8, "application/json");

        // Act
        var response = await SendAsync(new HttpMethod(method), path, content);

        // Assert
        Assert.Equal(statusCode, (int)response.StatusCode);
        AssertNoStore(response);
    }

    [Fact]
    public async Task O_403_de_outro_site_leva_no_store()
    {
        // Arrange
        string[] fetchSite = ["cross-site"];

        // Act
        var response = await SendAsync(HttpMethod.Post, "/api/auth/logout", fetchSite: fetchSite);

        // Assert
        Assert.Equal(403, (int)response.StatusCode);
        AssertNoStore(response);
    }

    [Fact]
    public async Task Excecao_nao_tratada_responde_500_com_no_store()
    {
        // Arrange
        ConfigureServices = services => services.AddSingleton<ILoginUseCase, ThrowingLoginUseCaseStub>();

        // Act
        var response = await LoginAsync();

        // Assert
        Assert.Equal(500, (int)response.StatusCode);
        AssertNoStore(response);
    }

    [Fact]
    public async Task Health_responde_Healthy_em_texto_puro_sem_consultar_o_banco()
    {
        // Arrange
        UseUnreachableDatabase();

        // Act
        var response = await Client.GetAsync("/health", CancellationToken);

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync(CancellationToken));
    }

    [Fact]
    public async Task Health_so_aceita_leitura()
    {
        // Arrange
        var client = Client;

        // Act
        var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/health"), CancellationToken);
        var post = await client.PostAsync("/health", null, CancellationToken);

        // Assert
        Assert.Equal(200, (int)head.StatusCode);
        Assert.Equal(405, (int)post.StatusCode);
    }

    [Fact]
    public async Task O_jwks_nao_consulta_o_banco()
    {
        // Arrange
        UseUnreachableDatabase();

        // Act
        var response = await Client.GetAsync("/.well-known/jwks.json", CancellationToken);

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
    }

    [Theory]
    [InlineData("OPTIONS")]
    [InlineData("POST")]
    public async Task Nenhuma_resposta_da_permissao_a_outra_origem(string method)
    {
        // Arrange
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/auth/login");
        request.Headers.Add("Origin", "https://outro.example.com");
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "content-type");
        if (method == "POST")
        {
            request.Content = JsonContent.Create(new { email = Email, password = Password });
        }

        // Act
        var response = await Client.SendAsync(request, CancellationToken);

        // Assert
        Assert.Equal(method == "POST" ? 401 : 405, (int)response.StatusCode);
        Assert.DoesNotContain(
            response.Headers, header => header.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase));
    }

    private static void AssertNoStore(HttpResponseMessage response) =>
        Assert.Equal("no-store", Assert.Single(response.Headers.GetValues("Cache-Control")));

    private void UseUnreachableDatabase() =>
        Settings["ConnectionStrings:DefaultConnection"] =
            "Host=127.0.0.1;Port=1;Database=nenhum;Username=nenhum;Password=nenhum;Timeout=1";

    private sealed class ThrowingLoginUseCaseStub : ILoginUseCase
    {
        public Task<ApiResponse<AuthResult>> ExecuteAsync(LoginRequest request, string? refreshToken) =>
            throw new InvalidOperationException("Falha provocada pelo teste.");
    }
}
