# Migrations

## Why startup `MigrateAsync()` is a Development-only convenience

```csharp
// Fine for local dev, single instance, Aspire orchestration
await app.MigrateDbAsync();
app.Run();
```

The moment a service scales to more than one instance (Azure Container Apps scaling
out, a rolling deploy with old and new revisions briefly both running), every instance
races to run `MigrateAsync()` against the same database on startup. Two instances
applying overlapping migrations concurrently is a real failure mode, not a
theoretical one, and a rolling deploy means the *old* code is still running against a
schema the *new* code already migrated.

```csharp
if (app.Environment.IsDevelopment())
{
    await app.MigrateDbAsync();
}
```

## Production: migrate as a separate step, not app startup

Two standard patterns — pick one:

**Migration bundle** — `dotnet ef migrations bundle` produces a self-contained
executable that runs once, before the new app revision receives traffic, as a
deploy-pipeline step or a Kubernetes/Container Apps init job:

```bash
dotnet ef migrations bundle --project src/Api --output ./efbundle
./efbundle --connection "$CONNECTION_STRING"
```

**Dedicated migrator worker** — a small console/worker project referencing the same
`DbContext`, run as a one-off job (Aspire `AddProject` with `WithExplicitStart()`, or a
CI/CD step) that does nothing but `await dbContext.Database.MigrateAsync()` and exits.
Preferred when migrations need managed-identity auth or other production-only wiring
that shouldn't live in the API's own startup path.

Either way: the API process itself never mutates schema on boot in production.

## Idempotent SQL scripts as a deployment artifact

For environments where a bundle/worker isn't available (manual DBA-gated deploys),
generate an idempotent script that's safe to re-run:

```bash
dotnet ef migrations script --idempotent --output migrate.sql
```

## Multi-step schema changes for zero-downtime deploys

A column rename or type change deployed as a single migration breaks the old app
revision the moment it lands, mid-rollout. Split it into backward-compatible steps
across separate deploys:

1. Add the new column/table alongside the old one (both revisions still work).
2. Deploy application code that writes to both, reads from the new one.
3. Backfill existing rows.
4. Deploy code that stops referencing the old column.
5. Drop the old column in a later migration, once nothing reads it.

Skip this ceremony for additive changes (new nullable column, new table) — those are
safe as a single migration since nothing depends on them yet.
