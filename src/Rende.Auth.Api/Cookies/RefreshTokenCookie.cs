using Rende.Auth.Application.DTOs;

namespace Rende.Auth.Api.Cookies;

// O cookie do token de renovação (RN-12).
public sealed class RefreshTokenCookie(TimeProvider timeProvider)
{
    // Com o prefixo, o navegador recusa o cookie sem Secure. O __Host-, mais forte, exigiria Path=/.
    private const string Name = "__Secure-rende-refresh";

    public string? Read(HttpRequest request) => request.Cookies[Name];

    public void Write(HttpResponse response, RefreshCookie cookie)
    {
        var options = Options();
        // Vence junto com a sessão.
        options.MaxAge = cookie.ExpiresAt - timeProvider.GetUtcNow();

        response.Cookies.Append(Name, cookie.Token, options);
    }

    public void Delete(HttpResponse response) => response.Cookies.Delete(Name, Options());

    // Os mesmos atributos para criar e para apagar. Sem Domain, o cookie vale só para o endereço que o criou.
    private static CookieOptions Options() => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = "/api/auth",
    };
}
