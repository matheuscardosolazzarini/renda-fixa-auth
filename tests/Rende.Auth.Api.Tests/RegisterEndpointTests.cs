using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-02 e RN-03 por HTTP, e o tipo de conteúdo que o cadastro e o login aceitam.
public sealed class RegisterEndpointTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    private const string ClosedMessage = "O cadastro de novas contas está fechado no momento.";

    // Uma senha da lista que a própria spec cita.
    private const string ListedPassword = "iloveyouiloveyou";

    [Fact]
    public async Task Cadastro_responde_201_com_o_token_de_acesso_a_conta_e_o_cookie()
    {
        // Arrange
        var email = "  Pessoa@Example.com ";

        // Act
        var response = await RegisterAsync(email);

        // Assert
        Assert.Equal(201, (int)response.StatusCode);
        Assert.Single(SetCookies(response));
        var body = await ReadJsonAsync(response);
        Assert.Equal(["statusCode", "success", "message", "data", "fields"], PropertyNames(body));
        Assert.Equal(201, body.GetProperty("statusCode").GetInt32());
        Assert.True(body.GetProperty("success").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("message").ValueKind);
        Assert.Empty(body.GetProperty("fields").EnumerateArray());
        var data = body.GetProperty("data");
        Assert.Equal(["accessToken", "expiresAt", "user"], PropertyNames(data));
        Assert.Equal(["id", "email"], PropertyNames(data.GetProperty("user")));
        Assert.Equal("Pessoa@Example.com", data.GetProperty("user").GetProperty("email").GetString());
        var sessions = await ReadSessionsAsync();
        Assert.Equal(data.GetProperty("user").GetProperty("id").GetGuid(), Assert.Single(sessions).UserId);
    }

    [Fact]
    public async Task Email_ja_cadastrado_responde_409_sem_abrir_sessao_nem_mandar_cookie()
    {
        // Arrange
        await CreateAccountAsync();

        // Act
        var response = await RegisterAsync("pessoa@example.com");

        // Assert
        await AssertRefusalAsync(
            response, 409, "Já existe uma conta com este e-mail. Entre com a sua senha.", "email");
        Assert.Empty(SetCookies(response));
        Assert.Empty(await ReadSessionsAsync());
        Assert.Equal(1, await CountAccountsAsync());
    }

    [Theory]
    [InlineData(null, "nova@example.com", Password)]
    [InlineData(null, "Pessoa@Example.com", Password)]
    [InlineData(null, "isso não é um e-mail", Password)]
    [InlineData(null, "nova@example.com", "curta")]
    [InlineData(null, null, null)]
    [InlineData("false", "nova@example.com", Password)]
    public async Task Cadastro_fechado_responde_403_antes_de_conferir_o_email_e_a_senha(
        string? setting, string? email, string? password)
    {
        // Arrange
        if (setting is null)
        {
            Settings.Remove(RegistrationKey);
        }
        else
        {
            Settings[RegistrationKey] = setting;
        }

        await CreateAccountAsync();

        // Act
        var response = await RegisterAsync(email, password);

        // Assert
        await AssertRefusalAsync(response, 403, ClosedMessage);
        Assert.Empty(SetCookies(response));
        Assert.Equal(1, await CountAccountsAsync());
    }

    [Theory]
    [InlineData(null, Password, "Informe o e-mail.", "email")]
    [InlineData("pessoa@semponto", Password, "Confira o e-mail: ele precisa ser parecido com nome@exemplo.com.", "email")]
    [InlineData(Email, null, "Informe a senha.", "password")]
    [InlineData(Email, "               ", "Informe a senha.", "password")]
    [InlineData(Email, "quatorze letra", "A senha precisa ter pelo menos 15 caracteres.", "password")]
    [InlineData("pessoa.teste@example.com", "Pessoa.Teste@Example.com", "A senha não pode ser igual ao e-mail.", "password")]
    [InlineData(Email, ListedPassword, "Esta senha é muito comum. Escolha outra.", "password")]
    public async Task Email_ou_senha_recusados_respondem_400_com_o_campo_e_nao_criam_conta(
        string? email, string? password, string message, string field)
    {
        // Arrange
        Assert.Equal(0, await CountAccountsAsync());

        // Act
        var response = await RegisterAsync(email, password);

        // Assert
        await AssertRefusalAsync(response, 400, message, field);
        Assert.Empty(SetCookies(response));
        Assert.Equal(0, await CountAccountsAsync());
    }

    [Fact]
    public async Task Senha_de_129_caracteres_responde_400()
    {
        // Arrange
        var password = new string('a', 129);

        // Act
        var response = await RegisterAsync(password: password);

        // Assert
        await AssertRefusalAsync(response, 400, "A senha pode ter no máximo 128 caracteres.", "password");
        Assert.Equal(0, await CountAccountsAsync());
    }

    [Theory]
    [InlineData(Email, ListedPassword)]
    [InlineData("pessoa.teste@example.com", "pessoa.teste@example.com")]
    public async Task Conta_que_ja_existe_com_senha_recusada_no_cadastro_entra_no_login(string email, string password)
    {
        // Arrange
        await CreateAccountAsync(email, password);

        // Act
        var response = await LoginAsync(email, password);

        // Assert
        Assert.Equal(200, (int)response.StatusCode);
        Assert.Single(SetCookies(response));
    }

    // Os três primeiros são os tipos que um site alheio envia sem a permissão do CORS.
    [Theory]
    [InlineData("register", "text/plain")]
    [InlineData("register", "application/x-www-form-urlencoded")]
    [InlineData("register", "multipart/form-data")]
    [InlineData("register", "text/json")]
    [InlineData("register", "application/problem+json")]
    [InlineData("register", null)]
    [InlineData("login", "text/plain")]
    [InlineData("login", "application/x-www-form-urlencoded")]
    [InlineData("login", "multipart/form-data")]
    [InlineData("login", "text/json")]
    [InlineData("login", "application/problem+json")]
    [InlineData("login", null)]
    public async Task Cadastro_e_login_so_aceitam_application_json(string action, string? contentType)
    {
        // Arrange
        await CreateAccountAsync();
        var email = action == "login" ? Email : "nova@example.com";
        var content = new ByteArrayContent(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { email, password = Password })));
        content.Headers.ContentType = contentType is null ? null : MediaTypeHeaderValue.Parse(contentType);

        // Act
        var response = await SendAsync(HttpMethod.Post, $"/api/auth/{action}", content);

        // Assert
        await AssertRefusalAsync(response, 415, "Não reconhecemos o formato dos dados enviados.");
        Assert.Equal("no-store", Header(response, "Cache-Control"));
        Assert.Empty(SetCookies(response));
        Assert.Equal(1, await CountAccountsAsync());
        Assert.Empty(await ReadSessionsAsync());
    }
}
