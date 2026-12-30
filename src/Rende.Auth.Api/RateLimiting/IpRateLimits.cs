using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Rende.Auth.Application.Common;

namespace Rende.Auth.Api.RateLimiting;

// RN-14 (D-11): janela fixa de 1 minuto, com uma partição por IP.
public static class IpRateLimits
{
    public const string LoginPolicy = "login";
    public const string RegisterPolicy = "register";
    public const string PasswordChangePolicy = "password-change";

    // Marca o pedido que o limite total já contou. Ver Total.
    internal const string CountedInTotal = "rate-limit:counted-in-total";

    // Quando a política da ação recusa, o middleware pede a vaga de novo, aos dois limitadores. Sem a marca, cada
    // recusa gastaria duas vagas do total. Só a política põe a marca, e ela só é consultada depois de o total aceitar.
    public static PartitionedRateLimiter<HttpContext> Total(int permitsPerMinute) =>
        PartitionedRateLimiter.Create<HttpContext, string>(context => context.Items.ContainsKey(CountedInTotal)
            ? RateLimitPartition.GetNoLimiter(CountedInTotal)
            : PerIp(context, permitsPerMinute));

    public static Func<OnRejectedContext, CancellationToken, ValueTask> RejectWith(string message) =>
        async (context, cancellationToken) =>
        {
            var response = context.HttpContext.Response;
            if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            {
                WriteRetryAfter(response, retryAfter);
            }

            await response.WriteAsJsonAsync(
                ApiResponse<object>.Error(StatusCodes.Status429TooManyRequests, message), cancellationToken);
        };

    // Em segundos inteiros, para cima: para baixo, quem obedecesse voltaria cedo demais.
    internal static void WriteRetryAfter(HttpResponse response, TimeSpan retryAfter) =>
        response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);

    internal static RateLimitPartition<string> PerIp(HttpContext context, int permitsPerMinute) =>
        RateLimitPartition.GetFixedWindowLimiter(ClientKey(context), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permitsPerMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true,
        });

    // O IPv4 e a forma mapeada dele em IPv6 são o mesmo cliente. Sem IP, todos dividem um limite: nunca ficam sem.
    private static string ClientKey(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;

        return address is null ? "unknown"
            : (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }
}

// O limite de uma ação, com o próprio texto: o 429 não depende do caminho escrito na URL.
public sealed class IpRateLimitPolicy(int permitsPerMinute, string message) : IRateLimiterPolicy<string>
{
    public Func<OnRejectedContext, CancellationToken, ValueTask>? OnRejected { get; } =
        IpRateLimits.RejectWith(message);

    public RateLimitPartition<string> GetPartition(HttpContext httpContext)
    {
        httpContext.Items[IpRateLimits.CountedInTotal] = true;

        return IpRateLimits.PerIp(httpContext, permitsPerMinute);
    }
}
