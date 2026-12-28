using Jellywatch.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Jellywatch.Api.Infrastructure.Persistence.Configurations;

public sealed class LibrarySourceConfiguration : IEntityTypeConfiguration<LibrarySource>
{
    public void Configure(EntityTypeBuilder<LibrarySource> entity)
    {
        entity.ToTable("library_source");
        entity.HasKey(x => x.Kind);
        entity.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(20);
        entity.Property(x => x.BaseUrl).HasColumnName("base_url").HasMaxLength(500);
        entity.Property(x => x.ProtectedApiKey).HasColumnName("protected_api_key");
        entity.Property(x => x.ConnectedAt).HasColumnName("connected_at");
    }
}
