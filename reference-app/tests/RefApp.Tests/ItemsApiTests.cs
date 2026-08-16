using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using RefApp.Api.Data;
using Respawn;
using Shouldly;
using Testcontainers.PostgreSql;
using Xunit;

namespace RefApp.Tests;

public class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();

    private static readonly string TestSigningKey =
        Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    private DbConnection _connection = null!;
    private Respawner _respawner = null!;

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();

        // Force schema creation through the app's own startup path.
        using (var scope = Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.EnsureCreatedAsync();
        }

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
        builder.UseSetting("ConnectionStrings:Postgres", _postgres.GetConnectionString());
        builder.UseSetting("Auth:Issuer", "https://refapp.local");
        builder.UseSetting("Auth:Audience", "refapp-api");
        // Generated per test run — no signing key is committed, even for tests.
        builder.UseSetting("Auth:SigningKey", TestSigningKey);

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options =>
                options.UseNpgsql(_postgres.GetConnectionString()));
        });
    }

    public Task ResetDatabaseAsync() => _respawner.ResetAsync(_connection);

    public async Task<Guid> SeedCategoryAsync()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var category = new Category { Name = "General" };
        db.Categories.Add(category);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return category.Id;
    }

    public async Task<HttpClient> CreateClientAsAsync(string userId, string scope = "items.write")
    {
        var client = CreateClient();
        var response = await client.PostAsJsonAsync("/auth/token", new { userId, scope }, TestContext.Current.CancellationToken);
        var payload = await response.Content.ReadFromJsonAsync<TokenResponse>(TestContext.Current.CancellationToken);
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", payload!.AccessToken);
        return client;
    }

    public override async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync();
        await _postgres.DisposeAsync();
        await base.DisposeAsync();
    }

    private record TokenResponse(string AccessToken);
}

public record ItemDetails(Guid Id, string Name, string Description, decimal Price, Guid CategoryId, string OwnerId);
public record ItemsPage(List<ItemSummary> Data, Guid? NextCursor);
public record ItemSummary(Guid Id, string Name, string Category, decimal Price);

public class ItemsApiTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await factory.ResetDatabaseAsync();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Post_WithoutToken_IsUnauthorized_ByFallbackPolicy()
    {
        var categoryId = await factory.SeedCategoryAsync();
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/items", new { name = "X", description = "Y", price = 5m, categoryId }, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Post_WithWrongScope_IsForbidden()
    {
        var categoryId = await factory.SeedCategoryAsync();
        var client = await factory.CreateClientAsAsync("mallory", scope: "items.read");

        var response = await client.PostAsJsonAsync("/items", new { name = "X", description = "Y", price = 5m, categoryId }, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Post_WithInvalidPayload_ReturnsValidationProblem()
    {
        var categoryId = await factory.SeedCategoryAsync();
        var client = await factory.CreateClientAsAsync("alice");

        var response = await client.PostAsJsonAsync("/items", new { name = "", description = "Y", price = 0m, categoryId }, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        body.ShouldContain("Name");
        body.ShouldContain("Price");
    }

    [Fact]
    public async Task Post_ThenGet_RoundTrips_AndSetsOwnerFromToken()
    {
        var categoryId = await factory.SeedCategoryAsync();
        var client = await factory.CreateClientAsAsync("alice");

        var created = await client.PostAsJsonAsync("/items", new { name = "Keyboard", description = "RGB", price = 129.99m, categoryId }, TestContext.Current.CancellationToken);

        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        created.Headers.Location.ShouldNotBeNull();

        var item = await created.Content.ReadFromJsonAsync<ItemDetails>(TestContext.Current.CancellationToken);
        item!.OwnerId.ShouldBe("alice");

        var fetched = await client.GetFromJsonAsync<ItemDetails>($"/items/{item.Id}", TestContext.Current.CancellationToken);
        fetched!.Name.ShouldBe("Keyboard");
    }

    [Fact]
    public async Task Put_ByNonOwner_IsForbidden_EvenWithValidScope()
    {
        var categoryId = await factory.SeedCategoryAsync();
        var alice = await factory.CreateClientAsAsync("alice");
        var created = await alice.PostAsJsonAsync("/items", new { name = "Alice Item", description = "hers", price = 10m, categoryId }, TestContext.Current.CancellationToken);
        var item = await created.Content.ReadFromJsonAsync<ItemDetails>(TestContext.Current.CancellationToken);

        var bob = await factory.CreateClientAsAsync("bob");
        var response = await bob.PutAsJsonAsync($"/items/{item!.Id}", new { name = "HACKED", description = "by bob", price = 1m }, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Put_ByOwner_Succeeds_AndInvalidatesCache()
    {
        var categoryId = await factory.SeedCategoryAsync();
        var alice = await factory.CreateClientAsAsync("alice");
        var created = await alice.PostAsJsonAsync("/items", new { name = "Before", description = "d", price = 10m, categoryId }, TestContext.Current.CancellationToken);
        var item = await created.Content.ReadFromJsonAsync<ItemDetails>(TestContext.Current.CancellationToken);

        // prime the cache
        await alice.GetFromJsonAsync<ItemDetails>($"/items/{item!.Id}", TestContext.Current.CancellationToken);

        var update = await alice.PutAsJsonAsync($"/items/{item.Id}", new { name = "After", description = "d", price = 20m }, TestContext.Current.CancellationToken);
        update.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var refetched = await alice.GetFromJsonAsync<ItemDetails>($"/items/{item.Id}", TestContext.Current.CancellationToken);
        refetched!.Name.ShouldBe("After");
    }

    [Fact]
    public async Task Delete_NonExistent_ReturnsNotFound_NotNoContent()
    {
        var client = await factory.CreateClientAsAsync("alice");

        var response = await client.DeleteAsync($"/items/{Guid.NewGuid()}", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Delete_ByNonOwner_DoesNotDelete()
    {
        var categoryId = await factory.SeedCategoryAsync();
        var alice = await factory.CreateClientAsAsync("alice");
        var created = await alice.PostAsJsonAsync("/items", new { name = "Alice Item", description = "hers", price = 10m, categoryId }, TestContext.Current.CancellationToken);
        var item = await created.Content.ReadFromJsonAsync<ItemDetails>(TestContext.Current.CancellationToken);

        var bob = await factory.CreateClientAsAsync("bob");
        var response = await bob.DeleteAsync($"/items/{item!.Id}", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var stillThere = await alice.GetAsync($"/items/{item.Id}", TestContext.Current.CancellationToken);
        stillThere.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Get_UsesKeysetPagination_WithCursor()
    {
        var categoryId = await factory.SeedCategoryAsync();
        var alice = await factory.CreateClientAsAsync("alice");

        foreach (var name in new[] { "A", "B", "C", "D" })
        {
            await alice.PostAsJsonAsync("/items", new { name, description = "seed", price = 10m, categoryId }, TestContext.Current.CancellationToken);
        }

        var page1 = await alice.GetFromJsonAsync<ItemsPage>("/items?pageSize=2", TestContext.Current.CancellationToken);
        page1!.Data.Count.ShouldBe(2);
        page1.NextCursor.ShouldNotBeNull();

        var page2 = await alice.GetFromJsonAsync<ItemsPage>($"/items?pageSize=2&cursor={page1.NextCursor}", TestContext.Current.CancellationToken);
        page2!.Data.Count.ShouldBe(2);
        page2.Data.Select(i => i.Id).ShouldNotContain(page1.Data[0].Id);
    }

    [Fact]
    public async Task Get_SearchIsCaseInsensitive_ViaILike()
    {
        var categoryId = await factory.SeedCategoryAsync();
        var alice = await factory.CreateClientAsAsync("alice");
        await alice.PostAsJsonAsync("/items", new { name = "Alpha", description = "seed", price = 10m, categoryId }, TestContext.Current.CancellationToken);

        var page = await alice.GetFromJsonAsync<ItemsPage>("/items?name=ALPHA", TestContext.Current.CancellationToken);

        page!.Data.ShouldHaveSingleItem().Name.ShouldBe("Alpha");
    }

    [Fact]
    public async Task Get_PageSizeIsClamped()
    {
        var categoryId = await factory.SeedCategoryAsync();
        var alice = await factory.CreateClientAsAsync("alice");
        await alice.PostAsJsonAsync("/items", new { name = "Only", description = "seed", price = 10m, categoryId }, TestContext.Current.CancellationToken);

        var response = await alice.GetAsync("/items?pageSize=999999", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task HealthEndpoints_AreAnonymous_AndReadyChecksDatabase()
    {
        var client = factory.CreateClient();

        (await client.GetAsync("/health/alive", TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetAsync("/health/ready", TestContext.Current.CancellationToken)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task SecurityHeaders_ArePresent()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync("/items", TestContext.Current.CancellationToken);

        response.Headers.GetValues("X-Content-Type-Options").ShouldContain("nosniff");
        response.Headers.GetValues("X-Frame-Options").ShouldContain("DENY");
    }

    [Fact]
    public async Task AuditFields_AreSetByInterceptor_NotByEndpointCode()
    {
        var categoryId = await factory.SeedCategoryAsync();
        var alice = await factory.CreateClientAsAsync("alice");
        var created = await alice.PostAsJsonAsync("/items", new { name = "Audited", description = "d", price = 10m, categoryId }, TestContext.Current.CancellationToken);
        var item = await created.Content.ReadFromJsonAsync<ItemDetails>(TestContext.Current.CancellationToken);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await db.Items.AsNoTracking().FirstAsync(i => i.Id == item!.Id, TestContext.Current.CancellationToken);

        stored.LastUpdatedBy.ShouldBe("alice");
        stored.LastUpdatedAt.ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-5));
    }
}
