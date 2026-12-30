using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rende.Auth.Domain.Entities;
using Rende.Auth.Infrastructure.Identity;

namespace Rende.Auth.Infrastructure.Configurations;

public class SessionConfiguration : IEntityTypeConfiguration<Session>
{
    public void Configure(EntityTypeBuilder<Session> builder)
    {
        builder.ToTable("SESSIONS");

        builder.HasKey(s => s.Id);

        // Id não tem setter público (definido em BaseEntity), então o EF precisa acessar o campo diretamente. E ele
        // nasce no construtor, nunca no banco.
        builder.Property(s => s.Id)
            .HasColumnName("ID")
            .ValueGeneratedNever()
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Property(s => s.UserId).HasColumnName("USER_ID");
        builder.Property(s => s.StartedAt).HasColumnName("STARTED_AT");
        builder.Property(s => s.LastUsedAt).HasColumnName("LAST_USED_AT");
        builder.Property(s => s.RevokedAt).HasColumnName("REVOKED_AT");
        builder.Property(s => s.PasswordFailures).HasColumnName("PASSWORD_FAILED_COUNT");
        builder.Property(s => s.PasswordPausedUntil).HasColumnName("PASSWORD_PAUSED_UNTIL");

        // O domínio não conhece a conta do Identity: a sessão guarda apenas o UserId.
        builder.HasOne<AuthUser>()
            .WithMany()
            .HasForeignKey(s => s.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(s => s.Tokens)
            .WithOne()
            .HasForeignKey(t => t.SessionId)
            .OnDelete(DeleteBehavior.Cascade);

        // A coleção exposta é só leitura: o EF preenche o campo.
        builder.Navigation(s => s.Tokens)
            .UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
