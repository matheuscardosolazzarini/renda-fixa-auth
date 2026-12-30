using Rende.Auth.Application.Accounts;

namespace Rende.Auth.Application.UseCases;

// DemoUser:Email, já validado: a senha dessa conta não se troca (RN-21). null: nenhuma conta é de demonstração.
public sealed record DemoAccountOptions(EmailAddress? Email);
