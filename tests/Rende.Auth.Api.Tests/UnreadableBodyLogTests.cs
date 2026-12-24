using System.Text;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-20: o leitor de JSON repete pedaços do corpo nas mensagens dele, e o corpo tem a senha. A captura pede o nível
// mais detalhado; só as categorias que escrevem a URL, que pode trazer senha, ficam de Warning para cima.
public sealed class UnreadableBodyLogTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    // Os pedaços que as mensagens do leitor repetem são curtos: procura-se o começo, e não só a senha inteira.
    private const string Secret = "tZq9-segredo-da-pessoa";

    public static TheoryData<string, string> Bodies() => new()
    {
        // Sem aspas: o leitor tenta ler como true e repete o começo.
        { "application/json", $$"""{"email":"pessoa@example.com","password":{{Secret}}}""" },
        { "application/json", $$"""{"email":"pessoa@example.com","password":"{{Secret}}""" },
        { "application/json", $$"""{"email":"pessoa@example.com","password":"{{Secret}}",}""" },
        { "application/json", $$"""{"email":"pessoa@example.com","password":["{{Secret}}"]}""" },
        // Como nome de campo, o texto entra no caminho que o leitor informa.
        { "application/json", $$"""{"{{Secret}}": }""" },
        { "application/json", $$"""{"{{Secret}}":{"a":} }""" },
        { "application/json", $$"""{"password":"\ud800{{Secret}}"}""" },
        { "application/json", Secret },
        { "application/json; charset=utf-16", $$"""{"password":"{{Secret}}"}x""" },
    };

    [Theory]
    [MemberData(nameof(Bodies))]
    public async Task O_corpo_que_nao_da_para_ler_nao_vai_para_o_log(string contentType, string body)
    {
        // Arrange
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        content.Headers.TryAddWithoutValidation("Content-Type", contentType);

        // Act
        var response = await SendAsync(HttpMethod.Post, "/api/auth/login", content);

        // Assert
        Assert.InRange((int)response.StatusCode, 400, 415);
        var everything = string.Join('\n', Logs.Entries.Select(entry => entry.Everything));
        Assert.NotEmpty(Logs.Entries);
        Assert.DoesNotContain("Zq9", everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("segredo", everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("'t'", everything, StringComparison.Ordinal);
        // A mensagem de quem não consegue decodificar leva os bytes que falharam.
        Assert.DoesNotContain("Unable to translate", everything, StringComparison.Ordinal);
    }
}
