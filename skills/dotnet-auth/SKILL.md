---
name: dotnet-auth
description: Use for any JWT, login, authentication, or authorization work in a .NET backend — Keycloak/Entra ID/external IdP integration, self-issued tokens, [Authorize] policies, roles, scopes, or refresh tokens.
---

# Authentication & authorization

## Which model

| Signal | Use |
|---|---|
| SSO across multiple apps/clients, enterprise IdP already exists, need social login | **External IdP** — [references/external-idp.md](references/external-idp.md) |
| Single API, no existing IdP, full control over login/signup UX needed | **Self-issued JWT** — [references/self-issued-jwt.md](references/self-issued-jwt.md) |
| Unsure | Default to external IdP — token issuance, MFA, password resets, and account
recovery are a lot of security surface to own yourself. Self-issue only when there's a
concrete reason (no IdP infra, offline/embedded scenario, learning exercise). |

Both models share everything below — the only difference is *who issues the token*.
The API's validation and authorization code is identical either way.

Beyond token validation, [references/hardening.md](references/hardening.md) covers the
gaps a validation-only setup leaves open: HTTPS/HSTS, security headers, pinning
accepted signing algorithms, **resource-based (ownership) authorization**, Data
Protection keys on multi-instance deployments, and keeping sensitive EF Core logging
out of production. Read it before calling an auth implementation done — endpoint-level
scope checks alone do not stop one user from editing another user's records.

## `JwtBearerOptions` — non-negotiable baseline

```csharp
public class JwtBearerOptionsSetup(IOptions<AuthOptions> authOptions, IHostEnvironment env)
    : IConfigureNamedOptions<JwtBearerOptions>
{
    public void Configure(string? name, JwtBearerOptions options) => Configure(options);

    public void Configure(JwtBearerOptions options)
    {
        options.Authority = authOptions.Value.Authority;
        options.Audience = authOptions.Value.Audience;
        options.MapInboundClaims = false;
        options.RequireHttpsMetadata = !env.IsDevelopment();
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        };
    }
}
```

`RequireHttpsMetadata = false` unconditionally (rather than gated on environment) is
the single most common copy-paste mistake — it silently stays off in production.
Leaving `TokenValidationParameters` at its defaults means a 5-minute `ClockSkew`,
which is generous enough to matter for short-lived tokens; state it explicitly and
tighten it.

## Secure by default

Register a fallback policy so a new endpoint is protected unless someone explicitly
opts it out — the opposite of the framework default:

```csharp
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build())
    .AddPolicy("ItemsWrite", policy => policy.RequireClaim("scope", "items.write"));
```

```csharp
group.MapGet("/", GetItemsEndpoint.Handle).AllowAnonymous(); // explicit opt-out
group.MapPost("/", CreateItemEndpoint.Handle).RequireAuthorization("ItemsWrite");
```

## `CurrentUser` instead of repeating claim lookups

`.RequireAuthorization()` already guarantees an authenticated principal by the time
the handler runs — stop re-checking for null/empty and re-reading claims in every
endpoint:

```csharp
public interface ICurrentUser
{
    string Id { get; }
    string? Email { get; }
}

public class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public string Id =>
        accessor.HttpContext?.User.FindFirstValue(JwtRegisteredClaimNames.Sub)
        ?? throw new InvalidOperationException("No authenticated user in context.");

    public string? Email =>
        accessor.HttpContext?.User.FindFirstValue(JwtRegisteredClaimNames.Email);
}
```

Key claim to use: `sub` (subject), not `email`. `sub` is always present on a valid
token and stable for the user's lifetime; `email` is only present if the `email`
scope was requested and the user actually has one on file — treating it as required
means an otherwise-valid authenticated user gets an unexplained 401.

## Rate limiting on auth and write routes

```csharp
builder.Services.AddRateLimiter(options =>
{
    options.AddFixedWindowLimiter("auth", limiterOptions =>
    {
        limiterOptions.PermitLimit = 5;
        limiterOptions.Window = TimeSpan.FromMinutes(1);
    });
});
```

```csharp
group.MapPost("/login", LoginEndpoint.Handle).RequireRateLimiting("auth");
```

## CORS

Allowlist origins from configuration in every environment except local development;
`AllowAnyOrigin()` and `AllowCredentials()` are mutually exclusive by design in
ASP.NET Core (the framework throws if you try) — if the API needs cookies/credentials
cross-origin, it must use an explicit origin list, never a wildcard.

## OpenAPI: OAuth2 PKCE for Swagger UI

Register a document transformer that adds the OAuth2 Authorization Code + PKCE
scheme and requires it on every operation, so "Authorize" in Swagger UI actually
attaches a token. Keep the swagger client's redirect URI environment-specific
(`http://localhost:5082/...` for local, the deployed origin elsewhere) — a redirect
URI hardcoded for local dev breaks the OAuth flow the moment the same client
registration is reused in a deployed environment.
