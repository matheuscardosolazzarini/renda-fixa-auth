namespace Rende.Auth.Domain.ValueObjects;

public static class SessionRules
{
    // RN-08: sem uso, a sessão vence antes; em uso, ela ainda para no teto, contado do login.
    public static readonly TimeSpan IdleLifetime = TimeSpan.FromDays(7);
    public static readonly TimeSpan AbsoluteLifetime = TimeSpan.FromDays(30);

    // RN-10: até aqui, reapresentar um token já trocado são duas abas renovando juntas, e não cópia.
    public static readonly TimeSpan ReuseGracePeriod = TimeSpan.FromSeconds(10);
}
