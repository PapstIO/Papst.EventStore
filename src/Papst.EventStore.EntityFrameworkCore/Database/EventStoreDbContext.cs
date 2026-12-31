using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Papst.EventStore.EntityFrameworkCore.Database;

public class EventStoreDbContext : DbContext
{
  public DbSet<EventStreamEntity> Streams { get; set; } = null!;
  public DbSet<EventStreamDocumentEntity> Documents { get; set; } = null!;
  public EventStoreDbContext(DbContextOptions options) : base(options)
  { }

  public EventStoreDbContext()
  { }

  protected override void OnModelCreating(ModelBuilder modelBuilder)
  {
    EntityTypeBuilder<EventStreamEntity> stream = modelBuilder.Entity<EventStreamEntity>();
    stream.HasKey(s => s.StreamId);

    EntityTypeBuilder<EventStreamDocumentEntity> evt = modelBuilder.Entity<EventStreamDocumentEntity>();
    evt.HasKey(s => s.Id);
    evt.HasIndex(s => s.StreamId);
    evt.HasIndex(s => s.Version);
    evt.HasIndex(s => new { s.StreamId, s.Version }).IsUnique();
    evt.HasIndex(s => new { s.Time, s.StreamId, s.Version });
    evt.Property(s => s.Name).HasMaxLength(100);
    evt.Property(s => s.TargetType).HasMaxLength(100);
    evt.Property(s => s.DataType).HasMaxLength(100);
    evt.Property(s => s.Data).HasMaxLength(10_000);
    evt.OwnsOne(
      s => s.MetaData, 
      metaData =>
      {
        metaData.ToJson();
        metaData.Property(p => p.UserId).HasMaxLength(50);
        metaData.Property(p => p.UserName).HasMaxLength(50);
        metaData.Property(p => p.TenantId).HasMaxLength(50);
        metaData.Property(p => p.Comment).HasMaxLength(255);
        // an owned Dictionary does not have any properties, so its values would not be stored
        metaData.Property(p => p.Additional)
          .HasConversion(
            additional => JsonSerializer.Serialize(additional, (JsonSerializerOptions?)null),
            json => JsonSerializer.Deserialize<Dictionary<string, string>>(json, (JsonSerializerOptions?)null),
            new ValueComparer<Dictionary<string, string>?>(
              (a, b) => a == b || (a != null && b != null && a.Count == b.Count && !a.Except(b).Any()),
              additional => additional == null ? 0 : additional.Count,
              additional => additional == null ? null : new Dictionary<string, string>(additional)))
          .Metadata.SetJsonValueReaderWriterType(typeof(AdditionalMetaDataJsonReaderWriter));
      });
  }
}
