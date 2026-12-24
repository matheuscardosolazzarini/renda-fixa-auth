using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Rende.Auth.Api.Tests;

// Faz o papel do endereço da conexão, que o TestServer não preenche.
internal sealed class RemoteIpStub : IStartupFilter
{
    public const string Header = "X-Test-Remote-Ip";

    // Na frente de todos os outros, como a conexão de verdade: antes de qualquer leitura do X-Forwarded-For.
    public static void AddTo(IServiceCollection services) =>
        services.Insert(0, ServiceDescriptor.Singleton<IStartupFilter>(new RemoteIpStub()));

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, following) =>
        {
            if (context.Request.Headers.TryGetValue(Header, out var address))
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(address.ToString());
            }

            return following(context);
        });
        next(app);
    };
}
