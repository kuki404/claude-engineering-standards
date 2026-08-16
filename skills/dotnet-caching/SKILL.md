---
name: dotnet-caching
description: Use whenever adding or reviewing caching in a .NET backend — HybridCache, OutputCache, IMemoryCache, read performance, or cache invalidation on a write path.
---

# Caching

**Rule #1: native stack only.** `HybridCache` is the default for anything cached in
code. Redis, if the deployment needs a shared L2, sits *behind* `HybridCache` as an
`IDistributedCache` implementation — feature code never talks to a Redis client
directly. This keeps cache code portable, gives you built-in stampede protection, and
means swapping or removing the distributed tier is a DI registration change, not a
rewrite.

## Pick the right layer

| Need | Use |
|---|---|
| Cache a computed/fetched value across requests, with stampede protection | `HybridCache` — [references/hybridcache.md](references/hybridcache.md) |
| Cache a whole GET endpoint's response | `OutputCache` — [references/outputcache.md](references/outputcache.md) |
| Cheap client-side revalidation (skip re-sending an unchanged body) | ETag + `If-None-Match` (see `outputcache.md`) |
| Process-local, non-serializable object (e.g. a compiled regex, a loaded plugin) | `IMemoryCache`, always with `SizeLimit` set |

## The invalidation rule

**Every write endpoint that mutates cached data invalidates the cache in the same
change that adds the write** — not as a follow-up. Tag cache entries by the resource
they represent (`item:{id}`, `items:list`) and call `RemoveByTagAsync`/
`EvictByTagAsync` from the write endpoint that dirties that tag. A cache with no
invalidation path is a bug waiting for a bug report.

## Anti-patterns

- Caching an `IQueryable` — it's a query definition, not a result; caching it caches
  nothing useful and can leak a `DbContext`-scoped object past its lifetime.
- Caching tracked EF Core entities — cache the projected DTO, never a tracked entity
  instance (stale change-tracker state, accidental cross-request sharing).
- A cache entry with no expiration — always set `Expiration` (and `LocalCacheExpiration`
  for the in-process tier); "cache forever" is an invalidation bug you haven't hit yet.
- Putting per-user data under a cache key that doesn't include the user/tenant id.
- Output-caching an authenticated response without `VaryByHeader`/a policy that
  accounts for the caller's identity — a shared cache entry can leak one user's
  response to another.
