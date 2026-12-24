using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Rende.Auth.Infrastructure.Configurations;

public class UserLoginConfiguration : IEntityTypeConfiguration<IdentityUserLogin<Guid>>
{
    public void Configure(EntityTypeBuilder<IdentityUserLogin<Guid>> builder)
    {
        builder.ToTable("USER_LOGINS");

        builder.HasKey(l => new { l.LoginProvider, l.ProviderKey });

        builder.Property(l => l.LoginProvider).HasColumnName("LOGIN_PROVIDER");
        builder.Property(l => l.ProviderKey).HasColumnName("PROVIDER_KEY");
        builder.Property(l => l.ProviderDisplayName).HasColumnName("PROVIDER_DISPLAY_NAME");
        builder.Property(l => l.UserId).HasColumnName("USER_ID");
    }
}
