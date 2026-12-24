using System.Collections.Concurrent;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Rende.Auth.Tests.Shared;

namespace Rende.Auth.Api.Tests;

// RN-14: de onde vem o IP que separa os limites. Com um login por minuto, o segundo pedido da mesma partição recebe 429.
public sealed class ForwardedHeadersTests : ApiTestBase
{
    private const string KnownNetworkKey = "ForwardedHeaders:KnownNetworks:0";
    private const string Proxy = "10.0.0.5";
    private const string Stranger = "203.0.113.9";

    private readonly ConcurrentQueue<(string Scheme, string Host)> _seen = new();

    public ForwardedHeadersTests(PostgreSqlFixture postgres)
        : base(postgres)
    {
        Settings["RateLimiting:LoginsPerMinute"] = "1";
        ConfigureServices = services =>
        {
            RemoteIpStub.AddTo(services);
            services.AddSingleton<IStartupFilter>(new RequestCaptureStub(_seen));
        };
    }

    [Theory]
    [InlineData(null, null, Stranger)]
    [InlineData(KnownNetworkKey, "10.0.0.0/8", Stranger)]
    // Com redes configuradas, só elas valem: o loopback deixa de ser um proxy.
    [InlineData(KnownNetworkKey, "10.0.0.0/8", "127.0.0.1")]
    [InlineData(KnownNetworkKey, "10.0.0.0/8", "::1")]
    // A chave do ASPNETCORE_FORWARDEDHEADERS_ENABLED esvazia a lista do framework: o serviço não pode herdar isso.
    [InlineData("ForwardedHeaders_Enabled", "true", Stranger)]
    public async Task X_Forwarded_For_de_quem_nao_e_o_proxy_configurado_nao_muda_a_particao(
        string? key, string? value, string remote)
    {
        // Arrange
        if (key is not null)
        {
            Settings[key] = value!;
        }

        var first = await LoginFromAsync(remote, "198.51.100.1");

        // Act
        var second = await LoginFromAsync(remote, "198.51.100.2");

        // Assert
        Assert.Equal(400, (int)first.StatusCode);
        Assert.Equal(429, (int)second.StatusCode);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.2")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    public async Task Sem_redes_configuradas_so_o_loopback_e_proxy(string remote)
    {
        // Arrange
        var first = await LoginFromAsync(remote, "198.51.100.1");

        // Act
        var other = await LoginFromAsync(remote, "198.51.100.2");
        var repeated = await LoginFromAsync(remote, "198.51.100.1");

        // Assert
        Assert.Equal(400, (int)first.StatusCode);
        Assert.Equal(400, (int)other.StatusCode);
        Assert.Equal(429, (int)repeated.StatusCode);
    }

    [Theory]
    [InlineData(Proxy)]
    [InlineData("::ffff:10.0.0.5")]
    public async Task Ips_diferentes_atras_do_proxy_configurado_tem_limites_separados(string proxy)
    {
        // Arrange
        Settings[KnownNetworkKey] = "10.0.0.0/8";
        var first = await LoginFromAsync(proxy, "198.51.100.1");

        // Act
        var other = await LoginFromAsync(proxy, "198.51.100.2");
        var repeated = await LoginFromAsync(proxy, "198.51.100.1");

        // Assert
        Assert.Equal(400, (int)first.StatusCode);
        Assert.Equal(400, (int)other.StatusCode);
        Assert.Equal(429, (int)repeated.StatusCode);
    }

    [Theory]
    [InlineData("1.1.1.1, 198.51.100.1", "2.2.2.2, 198.51.100.1")]
    // O penúltimo não vale nem quando o último é um endereço da rede do proxy.
    [InlineData("198.51.100.1, 10.0.0.9", "198.51.100.2, 10.0.0.9")]
    public async Task Com_varios_valores_so_vale_o_ultimo(string firstHeader, string secondHeader)
    {
        // Arrange
        Settings[KnownNetworkKey] = "10.0.0.0/8";
        var first = await LoginFromAsync(Proxy, firstHeader);

        // Act
        var second = await LoginFromAsync(Proxy, secondHeader);

        // Assert
        Assert.Equal(400, (int)first.StatusCode);
        Assert.Equal(429, (int)second.StatusCode);
    }

    [Theory]
    [InlineData("198.51.100.20", null, "::ffff:198.51.100.20", null)]
    [InlineData(Proxy, "198.51.100.1", Proxy, "::ffff:198.51.100.1")]
    [InlineData(Proxy, "198.51.100.1", "198.51.100.1", null)]
    public async Task Ipv4_e_a_forma_mapeada_em_ipv6_sao_o_mesmo_ip(
        string firstRemote, string? firstHeader, string secondRemote, string? secondHeader)
    {
        // Arrange
        Settings[KnownNetworkKey] = "10.0.0.0/8";
        var first = await LoginFromAsync(firstRemote, firstHeader);

        // Act
        var second = await LoginFromAsync(secondRemote, secondHeader);

        // Assert
        Assert.Equal(400, (int)first.StatusCode);
        Assert.Equal(429, (int)second.StatusCode);
    }

    [Fact]
    public async Task Sem_ip_conhecido_os_pedidos_dividem_uma_particao()
    {
        // Arrange
        var first = await LoginFromAsync(null, null);

        // Act
        var second = await LoginFromAsync(null, null);

        // Assert
        Assert.Equal(400, (int)first.StatusCode);
        Assert.Equal(429, (int)second.StatusCode);
    }

    [Fact]
    public async Task Do_proxy_so_o_x_forwarded_for_e_aceito()
    {
        // Arrange
        using var request = LoginRequestFrom("127.0.0.1", "198.51.100.1");
        request.Headers.Add("X-Forwarded-Proto", "http");
        request.Headers.Add("X-Forwarded-Host", "outro.example.com");

        // Act
        await Client.SendAsync(request, CancellationToken);

        // Assert
        Assert.Equal(("https", "localhost"), Assert.Single(_seen));
    }

    private async Task<HttpResponseMessage> LoginFromAsync(string? remote, string? forwardedFor)
    {
        using var request = LoginRequestFrom(remote, forwardedFor);
        return await Client.SendAsync(request, CancellationToken);
    }

    // E-mail malformado: o pedido passa pelo limite e é recusado sem o custo do hash.
    private static HttpRequestMessage LoginRequestFrom(string? remote, string? forwardedFor)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { email = "sem-arroba", password = Password }),
        };

        if (remote is not null)
        {
            request.Headers.Add(RemoteIpStub.Header, remote);
        }

        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        return request;
    }

    // O esquema e o host que sobram depois do pipeline inteiro.
    private sealed class RequestCaptureStub(ConcurrentQueue<(string Scheme, string Host)> seen) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, following) =>
            {
                await following(context);
                seen.Enqueue((context.Request.Scheme, context.Request.Host.Value!));
            });
            next(app);
        };
    }
}
