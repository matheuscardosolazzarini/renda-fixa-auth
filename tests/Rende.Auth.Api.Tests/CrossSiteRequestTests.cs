using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-13.
public sealed class CrossSiteRequestTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    private const string OtherSiteMessage = "Este pedido só pode ser feito pelo próprio Rende.";

    public static TheoryData<string, string[]> OtherSiteRequests()
    {
        var data = new TheoryData<string, string[]>();
        string[][] values =
        [
            ["cross-site"],
            ["same-site"],
            // Variações que um navegador não manda; na dúvida, recusa.
            ["Cross-Site"],
            ["SAME-SITE"],
            ["same-origin", "cross-site"],
            ["cross-site", "same-origin"],
            ["none, same-site"],
        ];

        foreach (var action in new[] { "refresh", "logout" })
        {
            foreach (var value in values)
            {
                data.Add(action, value);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(OtherSiteRequests))]
    public async Task Pedido_de_outro_site_responde_403_sem_tocar_na_sessao_nem_no_cookie(
        string action, string[] fetchSite)
    {
        // Arrange
        var token = await OpenSessionAsync();

        // Act
        var response = await SendAsync(HttpMethod.Post, $"/api/auth/{action}", token: token, fetchSite: fetchSite);

        // Assert
        await AssertRefusalAsync(response, 403, OtherSiteMessage);
        Assert.Empty(SetCookies(response));
        var session = Assert.Single(await ReadSessionsAsync());
        Assert.Null(session.RevokedAt);
        Assert.Null(Assert.Single(session.Tokens).ExchangedAt);
        Assert.Equal(200, (int)(await RefreshAsync(token)).StatusCode);
    }

    // Sem cookie, o caso de uso responderia 401 e apagaria o cookie: o filtro roda antes dele.
    [Fact]
    public async Task O_pedido_de_outro_site_e_recusado_antes_do_caso_de_uso()
    {
        // Arrange
        string? noCookie = null;

        // Act
        var response = await SendAsync(HttpMethod.Post, "/api/auth/refresh", token: noCookie, fetchSite: "cross-site");

        // Assert
        await AssertRefusalAsync(response, 403, OtherSiteMessage);
        Assert.Empty(SetCookies(response));
    }

    [Theory]
    [InlineData("refresh", "same-origin", 200)]
    [InlineData("refresh", "none", 200)]
    [InlineData("refresh", null, 200)]
    [InlineData("logout", "same-origin", 204)]
    [InlineData("logout", "none", 204)]
    [InlineData("logout", null, 204)]
    public async Task Pedido_do_proprio_site_ou_sem_o_cabecalho_passa(string action, string? fetchSite, int statusCode)
    {
        // Arrange
        var token = await OpenSessionAsync();
        string[] header = fetchSite is null ? [] : [fetchSite];

        // Act
        var response = await SendAsync(HttpMethod.Post, $"/api/auth/{action}", token: token, fetchSite: header);

        // Assert
        Assert.Equal(statusCode, (int)response.StatusCode);
    }
}
