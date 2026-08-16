# Writes

## `ExecuteUpdateAsync` / `ExecuteDeleteAsync` vs tracked `SaveChangesAsync`

Two genuinely different tools — picking wrong either wastes round-trips or silently
skips behavior you needed.

| | Set-based (`Execute*Async`) | Tracked (`SaveChangesAsync`) |
|---|---|---|
| Round-trips | 1 (no prior `SELECT`) | 2 (`SELECT` then `UPDATE`/`DELETE`) |
| Change tracker / interceptors | Bypassed | Runs (audit fields, domain events) |
| Concurrency tokens | Bypassed unless included in the `Where` | Enforced automatically |
| Cascade behavior configured in EF | Bypassed — only DB-level `ON DELETE` fires | Enforced |
| Best for | Bulk/conditional updates, simple deletes, hot paths | Anything with side effects, business rules, or multi-entity graphs |

Set-based write, checking the affected row count instead of assuming success:

```csharp
// PUT /items/{id} — price change only, no other fields, no need to load the entity
var rows = await db.Items
    .Where(i => i.Id == id)
    .ExecuteUpdateAsync(setters => setters
        .SetProperty(i => i.Price, request.Price)
        .SetProperty(i => i.LastUpdatedBy, currentUser.Id), ct);

return rows == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
```

EF Core 10 also accepts a plain `Func` for the setters (not just an expression tree),
which makes building the setter list dynamically far simpler when only some fields
are present in a PATCH-style request:

```csharp
var rows = await db.Items
    .Where(i => i.Id == id)
    .ExecuteUpdateAsync(setters =>
    {
        if (request.Price is { } price)
        {
            setters.SetProperty(i => i.Price, price);
        }
        if (request.Description is { } description)
        {
            setters.SetProperty(i => i.Description, description);
        }
    }, ct);
```

Delete, same row-count discipline:

```csharp
var rows = await db.Items.Where(i => i.Id == id).ExecuteDeleteAsync(ct);
return rows == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
```

Tracked write, when you need the change tracker (audit interceptor, concurrency
token, or the item participates in a larger business rule that isn't a single-column
change):

```csharp
var item = await db.Items.FirstOrDefaultAsync(i => i.Id == id, ct);
if (item is null)
{
    return TypedResults.NotFound();
}

item.Price = request.Price;
item.Description = request.Description;
// LastUpdatedBy set by a SaveChangesInterceptor — see modeling.md

await db.SaveChangesAsync(ct);
return TypedResults.NoContent();
```

## Concurrency

Add a rowversion token to any entity with concurrent writers instead of letting the
last write silently win:

```csharp
public class Item
{
    // ...
    public uint Version { get; set; }
}
```

```csharp
builder.Property(i => i.Version).IsRowVersion();
```

On PostgreSQL/Npgsql this maps a `uint` marked `IsRowVersion()` (or `[Timestamp]`) to
the built-in `xmin` system column — no extra column needed. (The older
`UseXminAsConcurrencyToken()` API is obsolete since Npgsql 7; use the standard EF
mechanism above.)

A concurrent conflicting write throws `DbUpdateConcurrencyException` — catch it at the
endpoint boundary and return 409:

```csharp
try
{
    await db.SaveChangesAsync(ct);
}
catch (DbUpdateConcurrencyException)
{
    return TypedResults.Conflict();
}
```

Set-based writes bypass the concurrency token unless you explicitly include it in the
`Where` clause and check the row count:

```csharp
var rows = await db.Items
    .Where(i => i.Id == id && i.Version == request.ExpectedVersion)
    .ExecuteUpdateAsync(s => s.SetProperty(i => i.Price, request.Price), ct);

return rows == 0 ? TypedResults.Conflict() : TypedResults.NoContent();
```

## Mixing set-based and tracked writes in one operation

If a single logical operation needs both an `Execute*Async` call and a tracked
`SaveChangesAsync`, wrap them in an explicit transaction so they commit or roll back
together. If the DbContext has an execution strategy configured (retries on transient
failure), use `CreateExecutionStrategy` so the whole block retries atomically:

```csharp
var strategy = db.Database.CreateExecutionStrategy();

await strategy.ExecuteAsync(async () =>
{
    await using var tx = await db.Database.BeginTransactionAsync(ct);

    await db.Items.Where(i => i.CategoryId == categoryId)
        .ExecuteUpdateAsync(s => s.SetProperty(i => i.CategoryId, newCategoryId), ct);

    db.AuditLogs.Add(new AuditLog { Action = "recategorize", CategoryId = newCategoryId });
    await db.SaveChangesAsync(ct);

    await tx.CommitAsync(ct);
});
```

Skip the transaction wrapper entirely when the operation is genuinely a single
`Execute*Async` or a single `SaveChangesAsync` — most endpoints don't need this.
