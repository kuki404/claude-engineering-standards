---
name: dotnet-testing
description: Use when writing or reviewing tests for a .NET backend — xUnit, integration tests, WebApplicationFactory, or Testcontainers setup.
---

# Testing

## Stack

- **xUnit** as the test framework.
- **`WebApplicationFactory<Program>`** for integration tests that exercise the real
  request pipeline (routing, auth, validation, `IExceptionHandler`) instead of unit-
  testing handler delegates in isolation.
- **Testcontainers (`Testcontainers.PostgreSql`)** for the database — never an
  in-memory provider (`UseInMemoryDatabase`) and never a mocked `DbContext`. In-memory
  doesn't translate LINQ the same way the real provider does and won't catch a query
  that fails to translate, a constraint violation, or `ILike`/provider-specific
  behavior. A real Postgres container in a test is the only thing that actually
  verifies the query works.
- **Respawn** to reset database state between tests instead of re-creating the
  container per test (fast) or letting state leak between tests (flaky).
- Assertion library: **Shouldly** or **AwesomeAssertions** — not `FluentAssertions`
  8+, which moved to a commercial license (Xceed) for anything beyond
  non-commercial/OSS use. AwesomeAssertions is an API-compatible fork if migrating
  existing FluentAssertions-based tests.

## Minimal setup for `Program.cs`

Top-level statement `Program.cs` needs to be visible to the test project:

```csharp
// at the end of Program.cs
public partial class Program;
```

## Integration test shape

```csharp
public class ItemsApiTests(ItemsApiFactory factory) : IClassFixture<ItemsApiFactory>
{
    [Fact]
    public async Task CreateItem_WithoutToken_ReturnsUnauthorized()
    {
        await factory.ResetDatabaseAsync();
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/items", new { name = "Test Item" });

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
```

The fixture starts one container for the whole class and resets data between tests
with Respawn — far faster than a container per test, and without the state leakage
that makes shared-database tests flaky:

```csharp
public class ItemsApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres =
        new PostgreSqlBuilder("postgres:17-alpine").Build();

    private DbConnection _connection = null!;
    private Respawner _respawner = null!;

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();

        _connection = new NpgsqlConnection(_postgres.GetConnectionString());
        await _connection.OpenAsync();

        _respawner = await Respawner.CreateAsync(_connection, new RespawnerOptions
        {
            SchemasToInclude = ["public"],
            DbAdapter = DbAdapter.Postgres
        });
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options =>
                options.UseNpgsql(_postgres.GetConnectionString()));
        });
    }

    public Task ResetDatabaseAsync() => _respawner.ResetAsync(_connection);

    public override async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync();
        await _postgres.DisposeAsync();
        await base.DisposeAsync();
    }
}
```

## Three API details that will fail the build if you get them wrong

**1. `IAsyncLifetime` changed in xUnit v3.** It now declares `ValueTask InitializeAsync()`
and inherits `DisposeAsync()` from `IAsyncDisposable` (also `ValueTask`). v2-style
`Task InitializeAsync()` / `new async Task DisposeAsync()` will not compile. Because
`WebApplicationFactory<T>` already provides a virtual `ValueTask DisposeAsync()`,
`override` it and chain to `base.DisposeAsync()` rather than hiding it with `new`.

**2. `new PostgreSqlBuilder()` (parameterless) is obsolete** in current Testcontainers
— pass the image to the constructor: `new PostgreSqlBuilder("postgres:17-alpine")`.
Under `TreatWarningsAsErrors` the old form is a build error, not a warning. Pin an
explicit image tag rather than taking the library default, so a test run doesn't
change behavior when the default image moves.

**3. xUnit v3's analyzer (xUnit1051) requires a cancellation token** on every call that
accepts one, so tests stay cancellable:

```csharp
var response = await client.PostAsJsonAsync("/items", payload, TestContext.Current.CancellationToken);
var item = await response.Content.ReadFromJsonAsync<ItemDto>(TestContext.Current.CancellationToken);
await db.SaveChangesAsync(TestContext.Current.CancellationToken);
```

This is an *error* under `TreatWarningsAsErrors`, and it fires on `HttpClient` calls,
`ReadFromJsonAsync`, `ReadAsStringAsync`, and every EF Core async method alike.

## Aspire end-to-end tests

For a test that needs the whole distributed application (API + Postgres + any other
resource) wired exactly as it runs in production, `DistributedApplicationTestingBuilder`
boots the actual `AppHost` in-process:

```csharp
var app = await DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>();
await using var runningApp = await app.BuildAsync();
await runningApp.StartAsync();

var httpClient = runningApp.CreateHttpClient("templateapp-api");
```

Reserve this for a handful of true end-to-end smoke tests — it's slower than a
`WebApplicationFactory` test and shouldn't be the default for every endpoint.

## What to test per slice

- One test file per feature slice, mirroring the `Features/` structure.
- Happy path + the specific failure modes the endpoint promises in its `Produces`
  metadata (404, validation 400, 401/403, 409 on concurrency conflicts).
- The shape of a ProblemDetails error response, not just the status code — a
  regression that changes the error body shape is still a breaking change for
  clients.
- Authorization: a request without the required scope/role gets 401/403, not a
  silent 200 with an empty or wrong response.
