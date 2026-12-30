using System.Text.Json;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-15: o documento OpenAPI, só em Development.
public sealed class OpenApiTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    private const string Path = "/openapi/v1.json";

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Fora_de_Development_o_documento_da_404_no_envelope(string environment)
    {
        // Arrange
        EnvironmentName = environment;

        // Act
        var response = await SendAsync(HttpMethod.Get, Path);

        // Assert
        await AssertRefusalAsync(response, 404, "Não encontramos o que você procura.");
    }

    [Fact]
    public async Task Em_Development_o_documento_tem_as_rotas_e_os_status_de_cada_uma()
    {
        // Arrange
        var expected = new Dictionary<string, string[]>
        {
            ["post /api/auth/register"] = ["201", "400", "403", "409", "413", "415", "429"],
            ["post /api/auth/login"] = ["200", "400", "401", "413", "415", "429"],
            ["post /api/auth/refresh"] = ["200", "401", "403", "409", "429"],
            ["post /api/auth/logout"] = ["204", "403", "429"],
            ["post /api/auth/change-password"] = ["200", "400", "401", "403", "409", "413", "415", "429"],
            ["post /api/auth/logout-all"] = ["204", "401", "403", "409", "429"],
            ["get /.well-known/jwks.json"] = ["200"],
        };

        // Act
        var document = await ReadDocumentAsync();

        // Assert
        var operations = document.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject().Select(operation => (
                Name: $"{operation.Name} {path.Name}",
                Statuses: PropertyNames(operation.Value.GetProperty("responses")).Order().ToArray())))
            .ToDictionary(operation => operation.Name, operation => operation.Statuses);
        Assert.Equal(expected.Keys.Order(), operations.Keys.Order());
        foreach (var (name, statuses) in expected)
        {
            Assert.Equal(statuses, operations[name]);
        }
    }

    [Theory]
    [InlineData("/api/auth/register")]
    [InlineData("/api/auth/login")]
    [InlineData("/api/auth/change-password")]
    public async Task O_corpo_do_pedido_e_anunciado_so_como_application_json(string path)
    {
        // Arrange
        string[] expected = ["application/json"];

        // Act
        var document = await ReadDocumentAsync();

        // Assert
        var content = document.GetProperty("paths").GetProperty(path).GetProperty("post")
            .GetProperty("requestBody").GetProperty("content");
        Assert.Equal(expected, PropertyNames(content));
    }

    [Fact]
    public async Task O_documento_nao_tem_o_token_de_renovacao_nem_o_cookie_como_campo()
    {
        // Arrange: a lista exata de todos os campos de corpo do serviço.
        string[] expected =
        [
            "accessToken", "currentPassword", "data", "email", "expiresAt", "fields", "id", "message", "newPassword",
            "password", "statusCode", "success", "user",
        ];

        // Act
        var document = await ReadDocumentAsync();

        // Assert
        var fields = new HashSet<string>();
        CollectFields(document, fields);
        Assert.Equal(expected, fields.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("refresh-token", document.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("rende-refresh", document.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    // Todo "properties" de esquema, onde quer que esteja no documento.
    private static void CollectFields(JsonElement element, HashSet<string> fields)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                CollectFields(item, fields);
            }
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (property.Name == "properties")
            {
                fields.UnionWith(PropertyNames(property.Value));
            }

            CollectFields(property.Value, fields);
        }
    }

    private async Task<JsonElement> ReadDocumentAsync()
    {
        EnvironmentName = "Development";

        var response = await SendAsync(HttpMethod.Get, Path);

        Assert.Equal(200, (int)response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        return await ReadJsonAsync(response);
    }
}
