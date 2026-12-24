using System.Buffers.Text;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-12: o cookie lido do cabeçalho cru, atributo por atributo.
public sealed class RefreshCookieTests(PostgreSqlFixture postgres) : ApiTestBase(postgres)
{
    private const string Epoch = "expires=Thu, 01 Jan 1970 00:00:00 GMT";

    [Theory]
    [InlineData("register", 201)]
    [InlineData("login", 200)]
    [InlineData("refresh", 200)]
    public async Task O_cookie_criado_ou_trocado_tem_exatamente_os_atributos_da_regra(string action, int statusCode)
    {
        // Arrange
        var token = action == "register" ? null : await OpenSessionAsync();

        // Act
        var response = action switch
        {
            "register" => await RegisterAsync(),
            "login" => await LoginAsync(),
            _ => await RefreshAsync(token),
        };

        // Assert
        Assert.Equal(statusCode, (int)response.StatusCode);
        var (value, attributes) = Parse(Assert.Single(SetCookies(response)));
        Assert.NotEmpty(value);
        Assert.NotEqual(token, value);
        // 7 dias, em segundos.
        Assert.Equal(Sorted("max-age=604800", "path=/api/auth", "secure", "samesite=strict", "httponly"), attributes);
    }

    [Theory]
    [InlineData("saída")]
    [InlineData("saída sem cookie")]
    [InlineData("renovação sem cookie")]
    [InlineData("renovação com token desconhecido")]
    [InlineData("renovação de sessão encerrada")]
    [InlineData("renovação com token reapresentado")]
    public async Task O_cookie_e_apagado_com_os_mesmos_atributos(string situation)
    {
        // Arrange
        var token = await OpenSessionAsync();
        if (situation == "renovação de sessão encerrada")
        {
            await LogoutAsync(token);
        }

        if (situation == "renovação com token reapresentado")
        {
            await RefreshAsync(token);
            Now = Start + TimeSpan.FromSeconds(11);
        }

        // Act
        var response = situation switch
        {
            "saída" => await LogoutAsync(token),
            "saída sem cookie" => await LogoutAsync(null),
            "renovação sem cookie" => await RefreshAsync(null),
            "renovação com token desconhecido" => await RefreshAsync("token-que-ninguem-emitiu"),
            _ => await RefreshAsync(token),
        };

        // Assert
        Assert.Equal(situation.StartsWith("saída", StringComparison.Ordinal) ? 204 : 401, (int)response.StatusCode);
        var (value, attributes) = Parse(Assert.Single(SetCookies(response)));
        Assert.Empty(value);
        Assert.Equal(Sorted(Epoch, "path=/api/auth", "secure", "samesite=strict", "httponly"), attributes);
    }

    [Fact]
    public async Task Perto_do_teto_de_30_dias_o_max_age_e_o_tempo_que_falta()
    {
        // Arrange
        var token = await OpenSessionAsync();
        foreach (var day in new[] { 6, 12, 18, 24 })
        {
            Now = Start + TimeSpan.FromDays(day);
            token = TokenFrom(await RefreshAsync(token));
        }

        Now = Start + TimeSpan.FromDays(30) - TimeSpan.FromHours(1);

        // Act
        var response = await RefreshAsync(token);

        // Assert
        var (_, attributes) = Parse(Assert.Single(SetCookies(response)));
        Assert.Contains("max-age=3600", attributes);
    }

    [Theory]
    [InlineData("register")]
    [InlineData("login")]
    [InlineData("refresh")]
    public async Task O_token_de_renovacao_nao_aparece_no_corpo_nem_nos_outros_cabecalhos(string action)
    {
        // Arrange
        var token = action == "register" ? null : await OpenSessionAsync();

        // Act
        var response = action switch
        {
            "register" => await RegisterAsync(),
            "login" => await LoginAsync(),
            _ => await RefreshAsync(token),
        };

        // Assert
        var value = TokenFrom(response);
        Assert.DoesNotContain(value, await response.Content.ReadAsStringAsync(CancellationToken));
        Assert.DoesNotContain(
            response.Headers.Where(header => header.Key != "Set-Cookie").SelectMany(header => header.Value),
            header => header.Contains(value, StringComparison.Ordinal));
    }

    [Fact]
    public async Task O_banco_guarda_so_o_hash_do_token()
    {
        // Arrange
        var token = await OpenSessionAsync();

        // Act
        var rows = await UseDatabaseAsync(context => context.Database
            .SqlQueryRaw<string>(
                """
                SELECT t::text AS "Value" FROM "REFRESH_TOKENS" t
                UNION ALL SELECT s::text FROM "SESSIONS" s
                UNION ALL SELECT u::text FROM "USERS" u
                """)
            .ToListAsync(CancellationToken));

        // Assert
        var everything = string.Join('\n', rows);
        Assert.Contains(Hex(SHA256.HashData(Encoding.UTF8.GetBytes(token))), everything);
        Assert.DoesNotContain(token, everything);
        Assert.DoesNotContain(Hex(Encoding.UTF8.GetBytes(token)), everything);
        Assert.DoesNotContain(Hex(Base64Url.DecodeFromChars(token)), everything);
    }

    // O cliente que guarda cookies, como um navegador: prova que o caminho e o Secure deixam o cookie voltar.
    [Fact]
    public async Task O_navegador_devolve_o_cookie_nas_rotas_de_auth_e_o_esquece_na_saida()
    {
        // Arrange
        using var browser = Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
        });
        await browser.PostAsJsonAsync(
            "/api/auth/register", new { email = Email, password = Password }, CancellationToken);

        // Act
        var renewed = await browser.PostAsync("/api/auth/refresh", null, CancellationToken);
        var left = await browser.PostAsync("/api/auth/logout", null, CancellationToken);
        var after = await browser.PostAsync("/api/auth/refresh", null, CancellationToken);

        // Assert
        Assert.Equal((200, 204, 401), ((int)renewed.StatusCode, (int)left.StatusCode, (int)after.StatusCode));
        Assert.All(await ReadSessionsAsync(), session => Assert.NotNull(session.RevokedAt));
    }

    private static (string Value, string[] Attributes) Parse(string header)
    {
        var parts = header.Split("; ");
        Assert.StartsWith($"{CookieName}=", parts[0]);

        return (parts[0][(CookieName.Length + 1)..], Sorted(parts[1..]));
    }

    private static string[] Sorted(params string[] attributes) => [.. attributes.Order(StringComparer.Ordinal)];

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}
