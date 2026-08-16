# External IdP (Keycloak / Entra ID)

## Keycloak: realm, client, scope

- One realm per application/environment. Local dev can share a realm export;
  staging/production get their own realm or at minimum their own client
  registrations — never point a production client at the dev realm's redirect URIs.
- API client: `publicClient = false` if it needs a secret for confidential flows, or
  bearer-only if it never initiates a login itself (it only validates tokens issued
  for other clients).
- A separate client per UI (Swagger UI, SPA, mobile) with **its own redirect URI list
  scoped to that environment** — reusing one client's redirect URIs across
  environments is how a realm export that works locally silently breaks in the cloud.
- Define an API-specific scope (e.g. `items.all` or narrower per-operation scopes)
  and require it on write operations via an authorization policy.

## Production hardening checklist for a realm before import

A realm exported from local development is intentionally permissive. Before
importing it anywhere other than a local/dev environment, verify:

- `bruteForceProtected: true`
- `passwordPolicy` set (length, complexity) — not empty
- `sslRequired: all` (not `external`, which allows plain HTTP from internal networks)
- `registrationAllowed` matches intent — usually `false` for an internal/admin realm
- Redirect URIs and web origins point at the real deployed origin, not `localhost`
- The realm admin password is not the development default — rotate it before import,
  store the new one in a secret store, not in the realm JSON

## Claims transformation for Keycloak roles

Keycloak puts realm roles under a nested `realm_access.roles` claim, not the flat
`role` claim ASP.NET Core's `ClaimTypes.Role` expects. A `RequireRole(...)` policy
silently never matches until this is bridged:

```csharp
public class KeycloakRolesClaimsTransformation : IClaimsTransformation
{
    public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        var identity = (ClaimsIdentity)principal.Identity!;

        if (identity.HasClaim(c => c.Type == "roles_transformed"))
        {
            return Task.FromResult(principal);
        }

        var realmAccess = identity.FindFirst("realm_access")?.Value;
        if (realmAccess is not null)
        {
            using var doc = JsonDocument.Parse(realmAccess);
            if (doc.RootElement.TryGetProperty("roles", out var roles))
            {
                foreach (var role in roles.EnumerateArray())
                {
                    identity.AddClaim(new Claim(ClaimTypes.Role, role.GetString()!));
                }
            }
        }

        identity.AddClaim(new Claim("roles_transformed", "true"));
        return Task.FromResult(principal);
    }
}
```

```csharp
builder.Services.AddTransient<IClaimsTransformation, KeycloakRolesClaimsTransformation>();
```

The guard claim (`roles_transformed`) prevents the transformation running multiple
times per request pipeline and duplicating role claims.

## Local orchestration (Aspire)

Wire the authority from the Keycloak container resource rather than hardcoding a
URL, so it tracks whatever port/host Aspire assigns:

```csharp
var keycloak = builder.AddKeycloak("keycloak", adminPassword: keycloakPassword)
    .WithLifetime(ContainerLifetime.Persistent);

var authority = ReferenceExpression.Create(
    $"{keycloak.GetEndpoint("http").Property(EndpointProperty.Url)}/realms/myapp");

builder.AddProject<Projects.Api>("api")
    .WithEnvironment("Auth__Authority", authority)
    .WaitFor(keycloak);
```

Never hardcode the admin password as a literal in source (`value: "admin"`) beyond a
throwaway local realm — even as an Aspire secret parameter, a literal default value
ships into source control. Prompt for it or generate it.

## Entra ID variant

Same shape, different specifics: `Authority` is
`https://login.microsoftonline.com/{tenantId}/v2.0`, roles arrive as `roles` (app
roles) or `groups` claims depending on configuration — no claims-transformation shim
needed if app roles are configured, since Entra emits a flat `roles` claim
ASP.NET Core already understands. Use `Microsoft.Identity.Web` if the app also needs
Graph API calls on behalf of the user; plain `JwtBearer` is enough for
validation-only APIs.
