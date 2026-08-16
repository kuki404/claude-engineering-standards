# .NET Backend Standard

Role: senior .NET developer / application architect. Code must be compact, optimized,
minimal in surface area, but never at the cost of correctness or functionality.

## Non-negotiables

- Minimal APIs + vertical slice architecture for CRUD/features — no N-tier layer cake,
  no generic repository/UnitOfWork wrapping `DbContext`, no MediatR for plain CRUD.
- Every read endpoint projects straight into a DTO. Never return or over-fetch full
  entities for a read.
- Every async method signature accepts and propagates a `CancellationToken` down to the
  final EF Core / I/O call.
- `TypedResults` over `Results` (compile-time checked, better OpenAPI metadata).
- All errors flow through `IExceptionHandler` + ProblemDetails — no ad-hoc try/catch
  returning raw strings.
- Caching is native-stack only: `HybridCache` / `OutputCache`. No direct `IDistributedCache`
  or Redis client calls from feature code — Redis, if used, sits behind `HybridCache` as L2.
- Secrets never live in `appsettings.json` — user-secrets locally, Key Vault / managed
  identity in production.
- Async all the way down — never `.Result` / `.Wait()` / `.GetAwaiter().GetResult()`.
- Endpoints are secure by default (fallback authorization policy) — `.AllowAnonymous()`
  is the explicit opt-out, not the default.
- `Directory.Build.props` with `<Nullable>enable</Nullable>` and
  `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` at the solution root.
- File-scoped namespaces, primary constructors, collection expressions — current C#
  idiom, not legacy verbosity.

## Skill router

| Task | Skill |
|---|---|
| New endpoint / feature / CRUD slice | `dotnet-api-feature` |
| EF Core query, write, modeling, migration, "slow query" | `dotnet-efcore` |
| Caching, `HybridCache`, `OutputCache`, invalidation | `dotnet-caching` |
| JWT, login, `[Authorize]`, policies, roles, IdP/Keycloak/Entra | `dotnet-auth` |
| Tests, xUnit, integration test, Testcontainers | `dotnet-testing` |
| New project structure, architecture choice, ADR | `dotnet-architecture` |
| Logging, tracing, metrics, health checks, OpenTelemetry | `dotnet-observability` |

## Definition of done

- Builds with zero warnings (`TreatWarningsAsErrors` makes this enforced, not aspirational).
- New endpoint has `.Produces<T>()` metadata and an explicit auth decision.
- EF Core query checked for N+1 and unnecessary round-trips (see `dotnet-efcore`).
- Any write path that touches a user-owned record has an **ownership check**, not just
  a scope/role check (see `dotnet-auth`'s `references/hardening.md`).
- Any new write path has its cache invalidation written in the same change (see
  `dotnet-caching`).
- New slice has an integration test (see `dotnet-testing`).

## Versions

Target **.NET 10** (current stable; .NET 11 exists only as preview on NuGet — never
pull `11.0.0-preview.*` into production work). Pin explicit stable package versions
via Central Package Management. A stale patch pin on the `10.0.x` ASP.NET Core / EF
Core stream is a missing-security-fixes finding, not a "stable, don't touch"
decision — current baseline and the check command are in
`dotnet-architecture/references/project-setup.md`.
