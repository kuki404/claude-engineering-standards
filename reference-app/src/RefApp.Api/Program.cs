using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using RefApp.Api.Data;
using RefApp.Api.Features.Items;
using RefApp.Api.Shared;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails()
                .AddExceptionHandler<GlobalExceptionHandler>();

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();
builder.Services.AddScoped<ClaimsPrincipalAccessor>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<AuditInterceptor>();
builder.Services.AddSingleton<IAuthorizationHandler, ItemOwnerHandler>();

// Secrets never live in appsettings.json. Locally: `dotnet user-secrets set "Auth:SigningKey" "<base64>"`.
// In production: Key Vault / managed identity. In Development only, fall back to an
// ephemeral key so the app runs out of the box without a committed secret.
if (string.IsNullOrEmpty(builder.Configuration["Auth:SigningKey"]))
{
    if (!builder.Environment.IsDevelopment())
    {
        throw new InvalidOperationException(
            "Auth:SigningKey is not configured. Supply it from a secret store.");
    }

    var ephemeralKey = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    builder.Configuration["Auth:SigningKey"] = ephemeralKey;
}

builder.Services.AddOptions<AuthOptions>()
                .Bind(builder.Configuration.GetSection(AuthOptions.SectionName))
                .ValidateDataAnnotations()
                .ValidateOnStart();

builder.Services.ConfigureOptions<JwtBearerOptionsSetup>();
builder.Services.AddAuthentication().AddJwtBearer();

// Secure by default: every endpoint requires auth unless it opts out with AllowAnonymous.
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
    .AddPolicy("ItemsWrite", policy => policy.RequireClaim("scope", "items.write"));

var connectionString = builder.Configuration.GetConnectionString("Postgres")
                       ?? throw new InvalidOperationException("ConnectionStrings:Postgres is not configured.");

builder.Services.AddDbContext<AppDbContext>((sp, options) =>
{
    options.UseNpgsql(connectionString);
    options.AddInterceptors(sp.GetRequiredService<AuditInterceptor>());

    if (builder.Environment.IsDevelopment())
    {
        options.EnableSensitiveDataLogging();
        options.EnableDetailedErrors();
    }
});

builder.Services.AddHybridCache(options =>
{
    options.DefaultEntryOptions = new Microsoft.Extensions.Caching.Hybrid.HybridCacheEntryOptions
    {
        Expiration = TimeSpan.FromMinutes(5),
        LocalCacheExpiration = TimeSpan.FromSeconds(30)
    };
});

builder.Services.AddHealthChecks()
    .AddCheck("self", () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy(), ["live"])
    .AddNpgSql(connectionString, tags: ["ready"]);

builder.Services.AddValidation();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    await next();
});

app.MapHealthChecks("/health/alive", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("live")
}).AllowAnonymous();

app.MapHealthChecks("/health/ready").AllowAnonymous();

app.MapItems();

// Test-only token minting endpoint, stands in for a real login flow.
app.MapPost("/auth/token", (TokenRequest request, TokenService tokens) =>
        TypedResults.Ok(new { accessToken = tokens.CreateAccessToken(request.UserId, request.Scope) }))
   .AllowAnonymous();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.EnsureCreatedAsync();
}

app.Run();

public record TokenRequest(string UserId, string Scope);

public partial class Program;
