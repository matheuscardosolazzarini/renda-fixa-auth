using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Rende.Auth.Domain.Entities;

namespace Rende.Auth.Infrastructure.Identity;

// A versão sem papéis: o serviço não tem autorização por papel.
public sealed class AuthDbContext(DbContextOptions<AuthDbContext> options) : IdentityUserContext<AuthUser, Guid>(options)
{
    public DbSet<Session> Sessions => Set<Session>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    // A base mapeia claims e tokens antes de o OnModelCreating os retirar, e o EF avisaria disso a cada partida.
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.ConfigureWarnings(warnings => warnings.Ignore(CoreEventId.MappedEntityTypeIgnoredWarning));

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // Nada usa claims nem tokens do Identity: o token de acesso e o de renovação são próprios.
        builder.Ignore<IdentityUserClaim<Guid>>();
        builder.Ignore<IdentityUserToken<Guid>>();

        // A de passkeys só entra se as opções do Identity pedirem a versão 3 do esquema. Retirada aqui, o conjunto de
        // tabelas não depende dessa opção. Sobrescrever SchemaVersion não serve: a base não lê a propriedade.
        builder.Ignore<IdentityUserPasskey<Guid>>();

        builder.ApplyConfigurationsFromAssembly(typeof(AuthDbContext).Assembly);
    }
}
