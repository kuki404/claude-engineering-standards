# OutputCache and HTTP-level caching

## Setup and policies

```csharp
builder.Services.AddOutputCache(options =>
{
    options.AddPolicy("Items", policy => policy
        .Expire(TimeSpan.FromSeconds(30))
        .SetVaryByQuery("pageNumber", "pageSize", "name")
        .Tag("items"));
});
```

```csharp
app.UseOutputCache();

group.MapGet("/", GetItemsEndpoint.Handle)
     .CacheOutput("Items");
```

Never apply an output-cache policy to an endpoint whose response depends on the
caller's identity or role unless the policy explicitly varies by that identity
(`SetVaryByHeader("Authorization")` or a custom `VaryByRule`) — otherwise one user's
cached response can be served to another.

## Invalidation from the write path

```csharp
// After a successful POST/PUT/DELETE on /items
await outputCacheStore.EvictByTagAsync("items", ct);
```

Same discipline as `HybridCache`: the write endpoint that dirties a tag evicts it in
the same change, not as a follow-up task.

## ETag / conditional GET

For a single-resource GET where the client may already hold a fresh copy, an ETag
lets the server answer with 304 and no body instead of re-sending the payload:

```csharp
public static async Task<IResult> Handle(
    Guid id, HttpContext http, AppDbContext db, CancellationToken ct)
{
    var item = await db.Items
        .Where(i => i.Id == id)
        .Select(i => new { i.Id, i.Name, i.Version })
        .FirstOrDefaultAsync(ct);

    if (item is null)
    {
        return TypedResults.NotFound();
    }

    var etag = $"\"{item.Version}\"";
    if (http.Request.Headers.IfNoneMatch == etag)
    {
        return TypedResults.StatusCode(StatusCodes.Status304NotModified);
    }

    http.Response.Headers.ETag = etag;
    return TypedResults.Ok(item);
}
```

A rowversion/concurrency token (see `dotnet-efcore`'s `writes.md`) doubles neatly as
the ETag source — it already changes exactly when the resource does.

## `Cache-Control` for CDN/proxy caching

For genuinely public, non-personalized responses, set `Cache-Control` so an upstream
CDN or reverse proxy can cache without round-tripping to the API at all:

```csharp
http.Response.Headers.CacheControl = "public, max-age=60";
```

Only for endpoints with no auth requirement and no per-caller variation — anything
behind `.RequireAuthorization()` should not set a public `Cache-Control`.

## `IMemoryCache`

Reserve for process-local, non-serializable objects that don't belong in a
distributed cache — a compiled `Regex`, a parsed configuration object rebuilt
occasionally. Always set a `SizeLimit` on the cache instance and a `Size` on each
entry, or an unbounded cache becomes a slow memory leak:

```csharp
builder.Services.AddMemoryCache(options => options.SizeLimit = 100);

memoryCache.Set(key, value, new MemoryCacheEntryOptions
{
    Size = 1,
    SlidingExpiration = TimeSpan.FromMinutes(10)
});
```

If the value is serializable and might benefit from being shared across instances,
it belongs in `HybridCache`, not here.
