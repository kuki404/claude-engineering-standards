# Modeling

## One `IEntityTypeConfiguration<T>` per entity

Keep constraints in the entity configuration, not scattered across DTOs with
different values. If a DTO needs the same bound for client-side validation, reference
a shared constant rather than restating the number.

```csharp
public static class ItemConstraints
{
    public const int NameMaxLength = 50;
    public const int DescriptionMaxLength = 500;
}

public class ItemEntityConfiguration : IEntityTypeConfiguration<Item>
{
    public void Configure(EntityTypeBuilder<Item> builder)
    {
        builder.Property(i => i.Name).HasMaxLength(ItemConstraints.NameMaxLength);
        builder.Property(i => i.Description).HasMaxLength(ItemConstraints.DescriptionMaxLength);
        builder.Property(i => i.Price).HasPrecision(9, 2);
        builder.Property(i => i.Version).IsRowVersion();

        builder.HasIndex(i => i.CategoryId);
    }
}
```

```csharp
public record CreateItemDto(
    [Required, StringLength(ItemConstraints.NameMaxLength)] string Name,
    [Required, StringLength(ItemConstraints.DescriptionMaxLength)] string Description);
```

Register all configurations by assembly scan, not one at a time:

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    modelBuilder.ApplyConfigurationsFromAssembly(typeof(ItemEntityConfiguration).Assembly);
}
```

## Named query filters (EF Core 10)

Named filters let a specific LINQ query opt out of just one filter instead of all of
them, which unnamed global filters forced (`IgnoreQueryFilters()` used to be all-or-
nothing).

```csharp
builder.HasQueryFilter("SoftDelete", i => !i.IsDeleted);
```

```csharp
// Include soft-deleted rows for this one admin query, keep every other filter active
var all = await db.Items.IgnoreQueryFilters(["SoftDelete"]).ToListAsync(ct);
```

## Audit fields via a `SaveChangesInterceptor`

Don't set `LastUpdatedBy`/`LastUpdatedAt` by hand in every write endpoint — an
interceptor applies it once, consistently, and can't be forgotten in a new endpoint.

```csharp
public class AuditInterceptor(IHttpContextAccessor httpContextAccessor) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData, InterceptionResult<int> result)
    {
        Apply(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Apply(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void Apply(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var userId = httpContextAccessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier)
                     ?? "system";

        foreach (var entry in context.ChangeTracker.Entries<IAuditable>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
            {
                entry.Entity.LastUpdatedBy = userId;
                entry.Entity.LastUpdatedAt = DateTimeOffset.UtcNow;
            }
        }
    }
}
```

```csharp
public interface IAuditable
{
    string LastUpdatedBy { get; set; }
    DateTimeOffset LastUpdatedAt { get; set; }
}
```

Register it on the context:

```csharp
options.AddInterceptors(serviceProvider.GetRequiredService<AuditInterceptor>());
```

This only fires on `SaveChangesAsync` — a set-based `ExecuteUpdateAsync` bypasses it,
so any write path that needs the audit trail must go through the tracked path (see
`writes.md`), or set the audit columns explicitly in the setter list.

## JSON columns and complex types

For a value that's genuinely structured but doesn't need its own table (address,
settings blob), map it as an owned/complex type stored as JSON rather than hand-
rolling serialization:

```csharp
builder.OwnsOne(i => i.Metadata, m => m.ToJson());
```

## `LeftJoin` / `RightJoin` (.NET 10 / EF Core 10)

.NET 10's LINQ gained first-class `LeftJoin`/`RightJoin` operators, and EF Core 10
translates them directly — no more `GroupJoin` + `SelectMany` + `DefaultIfEmpty`
workaround for a simple outer join:

```csharp
var result = db.Items
    .LeftJoin(db.Categories,
        item => item.CategoryId,
        category => category.Id,
        (item, category) => new ItemSummaryDto(item.Id, item.Name, category != null ? category.Name : "Uncategorized"));
```
