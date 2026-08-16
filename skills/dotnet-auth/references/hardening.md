# Hardening

Beyond token validation itself. Each item below is a real gap that a
validation-only auth setup leaves open.

## Transport: HTTPS redirection + HSTS

```csharp
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseHttpsRedirection();
```

HSTS is production-only on purpose — enabling it in development pins `localhost` to
HTTPS in the browser's HSTS cache and makes plain-HTTP local debugging fail in a way
that persists after you remove the setting.

## Security response headers

```csharp
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    await next();
});
```

For a pure JSON API these three are the meaningful ones. `Content-Security-Policy`
matters when the app also serves HTML (including a Swagger UI exposed beyond
development) — a JSON-only API gains little from it.

## Pin the accepted signing algorithms

`ValidateIssuerSigningKey` alone doesn't constrain *which* algorithm the token
claims. Pin the expected set so a token can't arrive signed with an algorithm you
never intended to accept:

```csharp
new TokenValidationParameters
{
    ValidateIssuer = true,
    ValidateAudience = true,
    ValidateLifetime = true,
    ValidateIssuerSigningKey = true,
    ValidIssuer = issuer,
    ValidAudience = audience,
    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
    ClockSkew = TimeSpan.FromSeconds(30)
};
```

Use `RsaSha256` for tokens from an external IdP (asymmetric — the API only ever holds
the public key) and `HmacSha256` for self-issued symmetric-key tokens. Current
`Microsoft.IdentityModel` already rejects `alg: none`, so this is defense in depth
against algorithm-substitution rather than a fix for an open hole.

## Resource-based authorization (ownership)

Scope and role policies answer "may this user call this endpoint" — they do **not**
answer "may this user modify *this particular record*". Without a resource check, any
authenticated user with `items.write` can edit every other user's items:

```csharp
public class ItemOwnerRequirement : IAuthorizationRequirement;

public class ItemOwnerHandler : AuthorizationHandler<ItemOwnerRequirement, Item>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        ItemOwnerRequirement requirement,
        Item resource)
    {
        var userId = context.User.FindFirstValue(JwtRegisteredClaimNames.Sub);

        if (userId is not null && userId == resource.OwnerId)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
```

```csharp
var item = await db.Items.FirstOrDefaultAsync(i => i.Id == id, ct);
if (item is null)
{
    return TypedResults.NotFound();
}

var result = await authorization.AuthorizeAsync(user, item, new ItemOwnerRequirement());
if (!result.Succeeded)
{
    return TypedResults.Forbid();
}
```

Register the handler as a singleton: `services.AddSingleton<IAuthorizationHandler, ItemOwnerHandler>()`.

A cheaper alternative for simple ownership: filter by owner in the query itself
(`.Where(i => i.Id == id && i.OwnerId == currentUser.Id)`) and return 404 when it
misses. That avoids a second round-trip and doesn't leak whether the id exists — but
it doesn't compose once several roles (owner, admin, delegated access) can act on the
same resource, which is where the handler earns its keep.

## Never log sensitive EF Core data in production

`EnableSensitiveDataLogging()` writes parameter *values* — emails, tokens, personal
data — into logs. Gate both diagnostic switches on environment:

```csharp
if (env.IsDevelopment())
{
    options.EnableSensitiveDataLogging();
    options.EnableDetailedErrors();
}
```

## Data Protection keys on multi-instance deployments

ASP.NET Core's Data Protection keyring defaults to local storage. On scale-out, each
instance generates its own keys, so anything protected by one instance (antiforgery
tokens, `ITicketStore` cookies, `IDataProtector` payloads) fails to unprotect on
another — usually surfacing as intermittent, instance-dependent auth failures.
Persist the keyring to shared storage (e.g. Azure Blob Storage) and encrypt it at
rest (Key Vault) for any app that uses Data Protection and runs more than one
replica. A pure bearer-token API that never calls `IDataProtector` doesn't need this.

## Failure responses

Return `TypedResults.Forbid()` (403) when an authenticated caller lacks permission,
and let the framework's challenge produce 401 for a missing/invalid token. Returning
a bare `Unauthorized()` from inside a handler that already passed
`.RequireAuthorization()` emits a 401 with no `WWW-Authenticate` challenge and tells
the client the wrong thing about what went wrong.
