namespace Rende.Auth.Application.Tokens;

public interface IPublicKeySource
{
    IReadOnlyList<PublicJwk> PublicKeys { get; }
}
