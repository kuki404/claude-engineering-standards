using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace RefApp.Api.Data;

public interface IAuditable
{
    string LastUpdatedBy { get; set; }
    DateTimeOffset LastUpdatedAt { get; set; }
}

public static class ItemConstraints
{
    public const int NameMaxLength = 50;
    public const int DescriptionMaxLength = 500;
}

public class Category
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
}

public class Item : IAuditable
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public required string Description { get; set; }
    public decimal Price { get; set; }
    public Guid CategoryId { get; set; }
    public Category? Category { get; set; }
    public required string OwnerId { get; set; }
    public bool IsDeleted { get; set; }
    public string LastUpdatedBy { get; set; } = "";
    public DateTimeOffset LastUpdatedAt { get; set; }
    public uint Version { get; set; }
}

public class CategoryEntityConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> builder)
    {
        builder.Property(c => c.Name).HasMaxLength(20);
        builder.HasIndex(c => c.Name).IsUnique();
    }
}

public class ItemEntityConfiguration : IEntityTypeConfiguration<Item>
{
    public void Configure(EntityTypeBuilder<Item> builder)
    {
        builder.Property(i => i.Name).HasMaxLength(ItemConstraints.NameMaxLength);
        builder.Property(i => i.Description).HasMaxLength(ItemConstraints.DescriptionMaxLength);
        builder.Property(i => i.Price).HasPrecision(9, 2);
        builder.Property(i => i.OwnerId).HasMaxLength(64);
        builder.Property(i => i.LastUpdatedBy).HasMaxLength(64);
        builder.Property(i => i.Version).IsRowVersion();

        builder.HasIndex(i => i.CategoryId);
        builder.HasQueryFilter("SoftDelete", i => !i.IsDeleted);
    }
}

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Item> Items => Set<Item>();
    public DbSet<Category> Categories => Set<Category>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ItemEntityConfiguration).Assembly);
    }
}
