using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Rende.Auth.Api.Cookies;
using Rende.Auth.Api.Filters;
using Rende.Auth.Api.RateLimiting;
using Rende.Auth.Application.Common;
using Rende.Auth.Application.DTOs;
using Rende.Auth.Application.UseCases;

namespace Rende.Auth.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(
    IRegisterUseCase registerUseCase,
    ILoginUseCase loginUseCase,
    IRefreshUseCase refreshUseCase,
    ILogoutUseCase logoutUseCase,
    IChangePasswordUseCase changePasswordUseCase,
    ILogoutAllUseCase logoutAllUseCase,
    RefreshTokenCookie refreshTokenCookie) : ControllerBase
{
    [HttpPost("register")]
    [EnableRateLimiting(IpRateLimits.RegisterPolicy)]
    [RequireJsonContentType]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Register([FromBody] RegisterRequest request) =>
        Respond(await registerUseCase.ExecuteAsync(request, refreshTokenCookie.Read(Request)));

    [HttpPost("login")]
    [EnableRateLimiting(IpRateLimits.LoginPolicy)]
    [RequireJsonContentType]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Login([FromBody] LoginRequest request) =>
        Respond(await loginUseCase.ExecuteAsync(request, refreshTokenCookie.Read(Request)));

    [HttpPost("refresh")]
    [RejectOtherSite]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Refresh()
    {
        var response = await refreshUseCase.ExecuteAsync(refreshTokenCookie.Read(Request));
        DeleteCookieIfSessionEnded(response.StatusCode);

        return Respond(response);
    }

    [HttpPost("logout")]
    [RejectOtherSite]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Logout()
    {
        var response = await logoutUseCase.ExecuteAsync(refreshTokenCookie.Read(Request));
        refreshTokenCookie.Delete(Response);

        // 204 não admite corpo: escrever o envelope lançaria InvalidOperationException.
        if (response.StatusCode == StatusCodes.Status204NoContent)
        {
            return NoContent();
        }

        return StatusCode(response.StatusCode, response);
    }

    [HttpPost("change-password")]
    [EnableRateLimiting(IpRateLimits.PasswordChangePolicy)]
    [RejectOtherSite]
    [RequireJsonContentType]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request)
    {
        var response = await changePasswordUseCase.ExecuteAsync(request, refreshTokenCookie.Read(Request));
        DeleteCookieIfSessionEnded(response.StatusCode);

        return Respond(response);
    }

    [HttpPost("logout-all")]
    [RejectOtherSite]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> LogoutAll()
    {
        var response = await logoutAllUseCase.ExecuteAsync(refreshTokenCookie.Read(Request));
        DeleteCookieIfSessionEnded(response.StatusCode);

        if (response.StatusCode == StatusCodes.Status204NoContent)
        {
            refreshTokenCookie.Delete(Response);
            return NoContent();
        }

        return StatusCode(response.StatusCode, response);
    }

    // Todo 401 da renovação, da troca de senha e da saída de todos apaga o cookie (RN-12). O 409 não mexe nele (RN-10).
    private void DeleteCookieIfSessionEnded(int statusCode)
    {
        if (statusCode == StatusCodes.Status401Unauthorized)
        {
            refreshTokenCookie.Delete(Response);
        }
    }

    // O token de renovação sai no cookie, e o corpo leva só a parte pública (RN-12).
    private ObjectResult Respond(ApiResponse<AuthResult> result)
    {
        if (result.Data is not null)
        {
            refreshTokenCookie.Write(Response, result.Data.Cookie);
        }

        var response = result.Map(data => data.Body);

        if (response.RetryAfter is { } retryAfter)
        {
            IpRateLimits.WriteRetryAfter(Response, retryAfter);
        }

        return StatusCode(response.StatusCode, response);
    }
}
