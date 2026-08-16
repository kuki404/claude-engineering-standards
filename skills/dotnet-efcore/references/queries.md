# Queries

## Project straight into a DTO

Don't fetch the entity and map it in memory — project inside the query so EF Core
generates a `SELECT` with only the needed columns and the right joins.

```csharp
// Wrong: fetches full entities, maps in memory, no query-level join control
var items = await db.Items.Include(i => i.Category).ToListAsync(ct);
var dtos = items.Select(i => new ItemSummaryDto(i.Id, i.Name, i.Category!.Name)).ToList();

// Right: one query, only the columns you asked for
var dtos = await db.Items
    .Select(i => new ItemSummaryDto(i.Id, i.Name, i.Category!.Name))
    .AsNoTracking()
    .ToListAsync(ct);
```

`Include()` before a `Select()` that projects into a non-entity type is silently
ignored — the navigation access inside `Select` is what generates the join. Keeping
the `Include` anyway just misleads the next reader into thinking eager-loading is
under control here.

`AsNoTracking()` only matters when you materialize tracked entity instances. On a
projection into a `record`/DTO there's nothing to track either way — keep the call for
readability on entity-returning queries, drop it on projections.

## AsSplitQuery for multiple collection includes

A single query with two or more `Include`d collections produces a cartesian-product
join that duplicates parent rows once per combination. Split it:

```csharp
var order = await db.Orders
    .Include(o => o.Items)
    .Include(o => o.Payments)
    .AsSplitQuery()
    .AsNoTracking()
    .FirstOrDefaultAsync(o => o.Id == id, ct);
```

One collection include is fine as a single query. Two or more → split, or project.

## Keyset (seek) pagination as the default

Offset pagination (`Skip(n).Take(size)`) does a full index scan up to `n` on every
page and needs a second `CountAsync` round-trip for the total. It gets slower the
deeper the client pages. Default to keyset pagination keyed on a stable, indexed,
unique-enough column (commonly `(CreatedAt, Id)` or just `Id` for a simple case):

```csharp
public record ItemsPageDto(IReadOnlyList<ItemSummaryDto> Data, Guid? NextCursor);

var query = db.Items.OrderBy(i => i.Id).AsQueryable();

if (cursor is { } after)
{
    query = query.Where(i => i.Id > after);
}

var page = await query
    .Take(pageSize + 1)
    .Select(i => new ItemSummaryDto(i.Id, i.Name, i.Category!.Name))
    .AsNoTracking()
    .ToListAsync(ct);

var hasNext = page.Count > pageSize;
var data = hasNext ? page[..pageSize] : page;
var nextCursor = hasNext ? data[^1].Id : (Guid?)null;

return new ItemsPageDto(data, nextCursor);
```

Reach for classic offset + `CountAsync()` only when the UI genuinely needs page
numbers or a total count (admin tables, "page 3 of 12") — and clamp `PageSize` to a
sane maximum (e.g. `Math.Clamp(pageSize, 1, 100)`) either way, so a client can't
request the entire table in one response.

## Filtering strings against PostgreSQL

`EF.Functions.Like` is case-sensitive on PostgreSQL. Use `ILike` (Npgsql-specific) for
case-insensitive matching instead of `ToLower()` on both sides, which defeats indexes:

```csharp
query = query.Where(i => EF.Functions.ILike(i.Name, $"%{search}%"));
```

## N+1 detection

Any loop that triggers a query per iteration — accessing a lazy-loaded or
unloaded navigation inside a `foreach` — is an N+1. Two defenses:
- Project everything the loop needs inside the original query (preferred).
- If lazy loading is enabled anywhere in the project, treat that as a smell: prefer
  explicit `Include`/projection over lazy-loading proxies.

Turn on `LogTo` with sensitive-data logging off in Development, or check
`pg_stat_statements`, to catch a burst of near-identical queries per request.

## Compiled queries for hot paths

For a query executed very frequently with the same shape (e.g. a lookup on every
request), a compiled query skips repeated query-tree compilation:

```csharp
private static readonly Func<AppDbContext, Guid, CancellationToken, Task<ItemDetailsDto?>> GetItemById =
    EF.CompileAsyncQuery((AppDbContext db, Guid id, CancellationToken _) =>
        db.Items
            .Where(i => i.Id == id)
            .Select(i => new ItemDetailsDto(i.Id, i.Name, i.CategoryId))
            .FirstOrDefault());
```

Only worth it for measured hot paths — EF Core's normal query caching already
handles the common case.

## Correlating queries with `TagWith`

```csharp
var items = await db.Items
    .TagWith("GetItems: paged list")
    .Select(i => new ItemSummaryDto(i.Id, i.Name, i.Category!.Name))
    .ToListAsync(ct);
```

The tag shows up as a SQL comment, making the query identifiable in
`pg_stat_statements` or slow-query logs without guessing which LINQ produced it.

## Raw SQL as an escape hatch

Use `FromSql`/`FromSqlInterpolated` (never raw string concatenation — it must be
interpolated or parameterized to avoid SQL injection) when a query needs a
database-specific feature LINQ can't express (window functions, full-text search,
recursive CTEs). Keep it scoped to that one query, still projected, still with `ct`.

```csharp
var results = await db.Database
    .SqlQuery<ItemSummaryDto>($"SELECT id, name FROM items WHERE price > {minPrice}")
    .ToListAsync(ct);
```
