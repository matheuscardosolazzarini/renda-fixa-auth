using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rende.Auth.Domain.Entities;

namespace Rende.Auth.Infrastructure.Configurations;

public class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> builder)
    {
        builder.ToTable("REFRESH_TOKENS");

        builder.HasKey(t => t.Id);

        // Sem o ValueGeneratedNever, o EF toma o token novo de uma sessão já carregada por linha existente, emite
        // UPDATE e toda troca falha.
        builder.Property(t => t.Id)
            .HasColumnName("ID")
            .ValueGeneratedNever()
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Property(t => t.SessionId).HasColumnName("SESSION_ID");
        builder.Property(t => t.TokenHash).HasColumnName("TOKEN_HASH");
        builder.Property(t => t.ExchangedAt).HasColumnName("EXCHANGED_AT");

        builder.HasIndex(t => t.TokenHash)
            .IsUnique();

        // Segunda trava da troca atômica (RN-09): mesmo com um erro no código, a sessão nunca tem dois tokens válidos.
        builder.HasIndex(t => t.SessionId)
            .IsUnique()
            .HasFilter("\"EXCHANGED_AT\" IS NULL");
    }
}
