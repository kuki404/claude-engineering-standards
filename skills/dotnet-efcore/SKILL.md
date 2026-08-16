---
name: dotnet-efcore
description: Use for any EF Core / DbContext / LINQ query, write operation, entity modeling, or migration work in a .NET backend — including "why is this query slow", pagination, concurrency, or schema change requests.
---

# EF Core execution

Decide the shape of the operation first, then jump to the relevant reference. Every
pattern below assumes `CancellationToken ct` is threaded through to the final call —
that is not optional.

## Decision guide

**Reading data?** → [references/queries.md](references/queries.md)
Default is: project straight into a DTO, `AsNoTracking()` only when materializing
entities, keyset pagination unless the caller genuinely needs a total count.

**Writing data?** → [references/writes.md](references/writes.md)
Default is: `ExecuteUpdateAsync`/`ExecuteDeleteAsync` (set-based, one round-trip) unless
you need change-tracking side effects (interceptors, concurrency tokens, cascade
behavior, domain events) — then use a tracked `SaveChangesAsync`. Never both in the
same logical operation without an explicit transaction.

**Shaping the model?** → [references/modeling.md](references/modeling.md)
`IEntityTypeConfiguration<T>` per entity, concurrency tokens on anything with concurrent
writers, named query filters for soft delete, audit fields via a `SaveChangesInterceptor`
— never set by hand in every endpoint.

**Changing the schema?** → [references/migrations.md](references/migrations.md)
Startup `MigrateAsync()` is a Development-only convenience. It races itself under
scale-out and has no place in a multi-instance production deployment.

## The five mistakes that show up in almost every draft

1. **`Include()` after/around a projection is a silent no-op.** EF Core only honors
   `Include` when the query materializes the entity itself. As soon as `.Select(...)`
   projects into a DTO, the `Include` is discarded — usually without a warning you'll
   notice. The join the projection needs is already generated from the navigation
   access inside `Select`; delete the `Include`.
2. **`ExecuteDeleteAsync()` / `ExecuteUpdateAsync()` return the affected row count —
   use it.** Ignoring it means a delete of a non-existent id silently returns 204 same
   as a real delete, and a conditional update can't tell "not found" from "no-op".
3. **`AsNoTracking()` placed after a DTO projection is dead code.** There's nothing left
   to track once you've projected into a plain record. Only put it before materializing
   tracked entities.
4. **Offset pagination (`Skip`/`Take` + separate `CountAsync`) costs two round-trips and
   gets slower as the offset grows.** Default to keyset (seek) pagination; only pay for
   `CountAsync` when the UI actually renders a total/page count.
5. **No `CancellationToken` on any EF call.** A client that disconnects mid-query keeps
   the database connection and transaction open until the query finishes anyway.

## Security

- **`EnableSensitiveDataLogging()` must never be on outside Development** — it writes
  parameter *values* (emails, tokens, personal data) into logs. Same for
  `EnableDetailedErrors()`. Gate both on `env.IsDevelopment()`.
- **Never concatenate user input into SQL.** `FromSql`/`SqlQuery` with an interpolated
  string parameterizes correctly; `FromSqlRaw` with a built-up string does not.
- **Ownership is not covered by endpoint authorization** — a user with the right scope
  can still read or modify another user's rows unless the query filters by owner or a
  resource-based check runs. See `dotnet-auth`'s `references/hardening.md`.

## Also verify

- Provider-specific string matching: `EF.Functions.Like` is case-sensitive on
  PostgreSQL — use `EF.Functions.ILike` with Npgsql, or normalize case in the model.
- A collection with no upper bound on page size (`PageSize` with no `[Range]`/clamp)
  lets a client request the entire table in one response.
- Domain constraints declared in exactly one place: the EF Core `IEntityTypeConfiguration`
  (or a shared constants class both the entity config and the request DTO's
  `[Range]`/`[StringLength]` attributes reference) — not restated with different values
  in the DTO and the entity.
