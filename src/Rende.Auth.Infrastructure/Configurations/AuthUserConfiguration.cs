using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Rende.Auth.Infrastructure.Identity;

namespace Rende.Auth.Infrastructure.Configurations;

public class AuthUserConfiguration : IEntityTypeConfiguration<AuthUser>
{
    public void Configure(EntityTypeBuilder<AuthUser> builder)
    {
        builder.ToTable("USERS");

        builder.HasKey(u => u.Id);

        builder.Property(u => u.Id).HasColumnName("ID");
        builder.Property(u => u.UserName).HasColumnName("USER_NAME");
        builder.Property(u => u.NormalizedUserName).HasColumnName("NORMALIZED_USER_NAME");
        builder.Property(u => u.Email).HasColumnName("EMAIL");
        builder.Property(u => u.NormalizedEmail).HasColumnName("NORMALIZED_EMAIL");
        builder.Property(u => u.EmailConfirmed).HasColumnName("EMAIL_CONFIRMED");
        // Anulável: uma conta de login externo não tem senha (RN-19).
        builder.Property(u => u.PasswordHash).HasColumnName("PASSWORD_HASH");
        builder.Property(u => u.SecurityStamp).HasColumnName("SECURITY_STAMP");
        builder.Property(u => u.ConcurrencyStamp).HasColumnName("CONCURRENCY_STAMP");
        builder.Property(u => u.PhoneNumber).HasColumnName("PHONE_NUMBER");
        builder.Property(u => u.PhoneNumberConfirmed).HasColumnName("PHONE_NUMBER_CONFIRMED");
        builder.Property(u => u.TwoFactorEnabled).HasColumnName("TWO_FACTOR_ENABLED");
        builder.Property(u => u.LockoutEnd).HasColumnName("LOCKOUT_END");
        builder.Property(u => u.LockoutEnabled).HasColumnName("LOCKOUT_ENABLED");
        builder.Property(u => u.AccessFailedCount).HasColumnName("ACCESS_FAILED_COUNT");

        builder.HasIndex(u => u.NormalizedUserName)
            .HasDatabaseName("IX_USERS_NORMALIZED_USER_NAME");

        // O índice de e-mail do Identity não é único: é este que garante uma conta por e-mail (RN-01).
        builder.HasIndex(u => u.NormalizedEmail)
            .HasDatabaseName("IX_USERS_NORMALIZED_EMAIL")
            .IsUnique();
    }
}
