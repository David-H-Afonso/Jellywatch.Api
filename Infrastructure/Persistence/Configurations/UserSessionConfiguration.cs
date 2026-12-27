using Jellywatch.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Jellywatch.Api.Infrastructure.Persistence.Configurations;

public sealed class UserSessionConfiguration : IEntityTypeConfiguration<UserSession>
{
    public void Configure(EntityTypeBuilder<UserSession> entity)
    {
        entity.ToTable("user_session");
        entity.HasKey(x => x.Id);
        entity.Property(x => x.Id).HasColumnName("id").HasMaxLength(64);
        entity.Property(x => x.UserId).HasColumnName("user_id");
        entity.Property(x => x.Device).HasColumnName("device").HasMaxLength(300);
        entity.Property(x => x.CreatedAt).HasColumnName("created_at");
        entity.Property(x => x.LastUsedAt).HasColumnName("last_used_at");
        entity.Property(x => x.ExpiresAt).HasColumnName("expires_at");
        entity.HasIndex(x => x.UserId);
        entity.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
