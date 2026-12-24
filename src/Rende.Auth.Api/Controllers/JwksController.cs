using Microsoft.AspNetCore.Mvc;
using Rende.Auth.Application.Tokens;

namespace Rende.Auth.Api.Controllers;

// Formato da RFC 7517, sem o envelope (RN-15): é o que a biblioteca de validação da renda-fixa-api lê.
[ApiController]
public sealed class JwksController(IPublicKeySource publicKeySource) : ControllerBase
{
    [HttpGet(".well-known/jwks.json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult Get() => Ok(new { keys = publicKeySource.PublicKeys });
}
