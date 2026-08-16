# HybridCache

## Setup

```csharp
builder.Services.AddHybridCache(options =>
{
    options.MaximumPayloadBytes = 1024 * 1024; // 1 MB
    options.DefaultEntryOptions = new HybridCacheEntryOptions
    {
        Expiration = TimeSpan.FromMinutes(5),        // L2 (distributed) lifetime
        LocalCacheExpiration = TimeSpan.FromSeconds(30) // L1 (in-process) lifetime
    };
});
```

If a distributed L2 is needed, register `IDistributedCache` (e.g. Redis) *before*
`AddHybridCache()` — `HybridCache` picks it up automatically as its second tier. No L2
registered means `HybridCache` runs as an in-process-only cache, which is a
perfectly valid default for a single-instance or low-scale service.

## `GetOrCreateAsync`

Use the interpolated-string key form — it's the form the API is optimized for, and it
reads as plainly as building the string yourself:

```csharp
public static async Task<ItemDetailsDto?> GetItem(
    Guid id, AppDbContext db, HybridCache cache, CancellationToken ct)
{
    return await cache.GetOrCreateAsync(
        $"item:{id}",
        async token => await db.Items
            .Where(i => i.Id == id)
            .Select(i => new ItemDetailsDto(i.Id, i.Name, i.CategoryId))
            .FirstOrDefaultAsync(token),
        cancellationToken: ct);
}
```

`GetOrCreateAsync` gives you stampede protection for free — concurrent callers asking
for the same missing key collapse into a single factory invocation instead of N
identical database hits.

## Tags and invalidation

Tag every cache entry with the resource identities it depends on, then invalidate by
tag from the write path that changes that resource:

```csharp
await cache.GetOrCreateAsync(
    $"item:{id}",
    async token => await LoadItem(db, id, token),
    tags: ["items", $"item:{id}"],
    cancellationToken: ct);
```

```csharp
// PUT /items/{id} — after the write succeeds
await cache.RemoveByTagAsync($"item:{id}", ct);
await cache.RemoveByTagAsync("items", ct); // list views that include this item
```

Tag limitations to design around:
- `*` is a reserved wildcard — `RemoveByTagAsync("*")` invalidates the entire cache,
  including untagged entries. Never use it as a literal tag value.
- No glob matching — `RemoveByTagAsync("item:")` does not match `item:123`. Tag names
  must be exact.
- A very large number of distinct tags per entry can cost measurable performance —
  tag by the handful of resource groupings a write actually needs to invalidate, not
  by every field that happened to go into the query.

## Key length

Keys longer than `HybridCacheOptions.MaximumKeyLength` (default 1024 chars) bypass
the cache silently rather than erroring — keep keys to identifiers, not serialized
request bodies.

## What to cache, and for how long

- Reference/lookup data (categories, config, feature flags) — longer `Expiration`
  (minutes to hours), safe because writes to this data are rare and always paired
  with an explicit tag invalidation.
- Per-entity detail reads — short-to-medium `Expiration` (seconds to a few minutes),
  tagged by entity id.
- Anything user-specific — include the user/tenant id in the key, never share a key
  across principals.
- Don't cache: paginated list results with highly variable query parameters (the key
  space explodes and hit rate drops to near zero) — prefer `OutputCache` with
  `VaryByQuery` for that instead, or cache only the first/default page.
