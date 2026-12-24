using System.Text.Json;
using Rende.Auth.Application.Common;
using Rende.Auth.Application.DTOs;

namespace Rende.Auth.Application.Tests.UseCases;

// RN-12 e D-9: o token de renovação só existe na parte do cookie.
public sealed class PublicResponseTests : UseCaseTestBase
{
    // As mesmas opções que o ASP.NET Core usa para escrever o corpo da resposta.
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task O_json_de_cadastro_login_e_renovacao_tem_so_a_parte_publica()
    {
        // Arrange
        var responses = await RegisterLoginAndRefreshAsync();

        // Act
        var bodies = responses.Select(r => JsonSerializer.Serialize(r.Map(result => result.Body), Web)).ToList();

        // Assert
        Assert.All(responses.Zip(bodies), pair =>
        {
            var (response, json) = pair;
            var body = response.Data!.Body;
            Assert.Equal(
                $$$"""
                {"statusCode":{{{response.StatusCode}}},"success":true,"message":null,"data":{"accessToken":"{{{body.AccessToken}}}","expiresAt":"2026-01-10T12:13:00+00:00","user":{"id":"{{{body.User.Id}}}","email":"{{{Email}}}"}},"fields":[]}
                """,
                json);
            AssertDoesNotContain(json, response.Data.Cookie.Token);
        });
        Assert.Equal([201, 200, 200], responses.Select(r => r.StatusCode));
    }

    [Fact]
    public async Task Serializar_o_resultado_inteiro_tambem_nao_leva_o_token_de_renovacao()
    {
        // Arrange
        var responses = await RegisterLoginAndRefreshAsync();

        // Act
        var bodies = responses.Select(r => JsonSerializer.Serialize(r, Web)).ToList();

        // Assert
        Assert.All(responses.Zip(bodies), pair => AssertDoesNotContain(pair.Second, pair.First.Data!.Cookie.Token));
    }

    [Fact]
    public async Task Nenhum_ToString_imprime_token_senha_nem_e_mail()
    {
        // Arrange
        var responses = await RegisterLoginAndRefreshAsync();
        object[] requests = [new RegisterRequest(Email, Password), new LoginRequest(Email, Password)];

        // Act
        var texts = responses
            .SelectMany(r => new object[]
            {
                r, r.Data!, r.Data!.Body, r.Data.Body.User, r.Data.Cookie, r.Map(result => result.Body),
            })
            .Concat(requests)
            .Select(value => value.ToString()!)
            .ToList();

        // Assert
        var secrets = responses
            .SelectMany(r => new[] { r.Data!.Cookie.Token, r.Data.Body.AccessToken })
            .Append(Email)
            .Append(Password)
            .ToArray();
        Assert.All(texts, text => AssertDoesNotContain(text, secrets));
    }

    private async Task<List<ApiResponse<AuthResult>>> RegisterLoginAndRefreshAsync()
    {
        var registered = await Register().ExecuteAsync(new RegisterRequest(Email, Password), null);
        var loggedIn = await Login().ExecuteAsync(new LoginRequest(Email, Password), null);
        var refreshed = await Refresh().ExecuteAsync(loggedIn.Data!.Cookie.Token);

        return [registered, loggedIn, refreshed];
    }
}
