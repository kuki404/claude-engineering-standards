# Claude Engineering Standards

An opinionated engineering standard for Claude Code, delivered as a global `CLAUDE.md`
plus a set of skills that agents load on demand. The goal is code that is compact and
optimized — minimal surface area, without giving up correctness.

**Scope today: .NET 10 backend, database, and security.** Frontend is not covered yet;
the `skills/` layout is designed so frontend skills can be added alongside the existing
ones without restructuring.

Every code sample in this repo was compiled against a real .NET 10 SDK, and the
patterns are exercised end-to-end by the reference application's 14 integration tests
running against a real PostgreSQL container.

## What's here

| Path | What it is |
|---|---|
| [`CLAUDE.md`](CLAUDE.md) | The standard itself: non-negotiables, skill router, definition of done. Loaded into every session. |
| [`skills/`](skills) | Seven skills Claude loads on demand for the task at hand. |
| [`reference-app/`](reference-app) | A working API implementing the standard, with integration tests that prove it. |

## The skills

| Skill | Covers |
|---|---|
| `dotnet-api-feature` | Vertical-slice endpoint scaffold, `TypedResults`, validation, copy-paste templates |
| `dotnet-efcore` | Query projection, keyset pagination, set-based vs tracked writes, concurrency, migrations |
| `dotnet-caching` | `HybridCache` (L1/L2, tags, stampede protection), `OutputCache`, ETag, invalidation discipline |
| `dotnet-auth` | JWT for both external IdP and self-issued, policies, refresh-token rotation, **hardening** |
| `dotnet-testing` | xUnit v3, `WebApplicationFactory`, Testcontainers, Respawn |
| `dotnet-architecture` | NFRs → structural style, ADRs, project setup, package baseline |
| `dotnet-observability` | OpenTelemetry, health checks, `LoggerMessage`, ProblemDetails |

## Install

```bash
git clone https://github.com/kuki404/claude-engineering-standards.git
cd claude-engineering-standards
./install.sh
```

This copies `CLAUDE.md` and `skills/` into `~/.claude/`, where Claude Code picks them
up for every project. To scope them to a single project instead, copy them into that
project's `.claude/` directory.

## Run the reference app

Needs Docker and the .NET 10 SDK.

```bash
docker run -d --name refapp-pg -e POSTGRES_PASSWORD=postgres -e POSTGRES_DB=refapp -p 55432:5432 postgres:17-alpine
cd reference-app
dotnet run --project src/RefApp.Api
```

The integration tests start their own PostgreSQL container, so they need no setup:

```bash
cd reference-app
dotnet run --project tests/RefApp.Tests
```

## What the reference app demonstrates

Each of these is asserted by a test, not just written down:

- Endpoints are **secure by default** — a fallback policy makes an unauthenticated
  request 401 without the endpoint opting in; `AllowAnonymous` is the explicit opt-out.
- **Ownership is enforced per record.** A caller with a valid token *and* the correct
  scope still gets 403 when editing someone else's item — the failure mode that
  endpoint-level scope checks alone do not catch.
- **`ExecuteDeleteAsync` row count decides the status code**, so deleting a
  non-existent id returns 404 instead of a misleading 204.
- **Keyset pagination** issues a single `WHERE id > @after ... LIMIT n` query — no
  offset scan, no second `COUNT` round-trip.
- **Cache invalidation ships with the write** — a `PUT` evicts the tags it dirties, so
  the next read is fresh rather than stale.
- **Audit fields are set by a `SaveChangesInterceptor`**, not repeated in every handler.
- **Concurrency tokens map to PostgreSQL `xmin`** (visible as `RETURNING xmin` in the
  generated SQL).
- **No secret is committed.** The JWT signing key comes from user-secrets or a secret
  store; in Development the app generates an ephemeral key so it still runs
  out of the box.

## Versions

Targets **.NET 10** (current stable). Package versions are pinned centrally in
`reference-app/Directory.Packages.props`; the verified baseline and the rationale for
keeping patches current live in
[`skills/dotnet-architecture/references/project-setup.md`](skills/dotnet-architecture/references/project-setup.md).

## License

MIT.
