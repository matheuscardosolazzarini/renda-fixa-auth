namespace Rende.Auth.Application.Tokens;

public interface IAccessTokenIssuer
{
    AccessToken Issue(Guid userId);
}
