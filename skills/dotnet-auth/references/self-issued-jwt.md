# Self-issued JWT

Own the full login/token lifecycle only when there's no external IdP in the picture.
This is more security surface than validating someone else's tokens — get the
lifecycle right.

## ASP.NET Core Identity as the user store

Don't hand-roll password hashing/storage — `Identity` already does salted hashing,
lockout, and email/username uniqueness correctly:

```csharp
builder.Services
    .AddIdentityCore<ApplicationUser>(options =>
    {
        options.Password.RequiredLength = 12;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddEntityFrameworkStores<AppDbContext>();
```

## Issuing tokens

Short-lived access token (~15 minutes), signed with a key that never lives in source
control (user-secrets locally, Key Vault/managed identity in production):

```csharp
public class TokenService(IOptions<JwtSigningOptions> options)
{
    public string CreateAccessToken(ApplicationUser user)
    {
        var handler = new JsonWebTokenHandler();
        var key = new SymmetricSecurityKey(Convert.FromBase64String(options.Value.SigningKey));

        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([
                new Claim(JwtRegisteredClaimNames.Sub, user.Id),
                new Claim(JwtRegisteredClaimNames.Email, user.Email ?? "")
            ]),
            Expires = DateTime.UtcNow.AddMinutes(15),
            Issuer = options.Value.Issuer,
            Audience = options.Value.Audience,
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
        };

        return handler.CreateToken(descriptor);
    }
}
```

`JsonWebTokenHandler` (not the older `JwtSecurityTokenHandler`) is the current,
faster token handler and the one `Microsoft.IdentityModel.JsonWebTokens` is built
around.

## Refresh tokens: rotation, hashed storage, reuse detection

A refresh token is a long-lived bearer credential — treat it like a password, not
like the access token:

- **Never store it in plaintext.** Store a hash (SHA-256 is enough — it's not a
  password needing slow hashing, it's a high-entropy random token being looked up by
  exact match).
- **Rotate on every use.** Each refresh exchange issues a new refresh token and
  invalidates the one just used. A refresh token is single-use.
- **Detect reuse.** If a refresh token that's already been rotated (and therefore
  should be dead) is presented again, that's a signal it was stolen and used by both
  the legitimate client and an attacker. Revoke the *entire token family* (every
  token descended from the same original login), not just the one presented.

```csharp
public class RefreshToken
{
    public Guid Id { get; set; }
    public required string TokenHash { get; set; }
    public required string UserId { get; set; }
    public Guid FamilyId { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? ReplacedByTokenId { get; set; }
}
```

```csharp
public async Task<IResult> Refresh(string presentedToken, AppDbContext db, CancellationToken ct)
{
    var hash = Hash(presentedToken);
    var token = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);

    if (token is null)
    {
        return TypedResults.Unauthorized();
    }

    if (token.RevokedAt is not null || token.ExpiresAt < DateTimeOffset.UtcNow)
    {
        // already used/expired — if it was already revoked via rotation, this is reuse
        if (token.RevokedAt is not null)
        {
            await db.RefreshTokens
                .Where(t => t.FamilyId == token.FamilyId && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, DateTimeOffset.UtcNow), ct);
        }

        return TypedResults.Unauthorized();
    }

    var next = new RefreshToken
    {
        Id = Guid.NewGuid(),
        TokenHash = Hash(GenerateNewToken()),
        UserId = token.UserId,
        FamilyId = token.FamilyId,
        ExpiresAt = DateTimeOffset.UtcNow.AddDays(30)
    };

    token.RevokedAt = DateTimeOffset.UtcNow;
    token.ReplacedByTokenId = next.Id;

    db.RefreshTokens.Add(next);
    await db.SaveChangesAsync(ct);

    return TypedResults.Ok(new { accessToken = "...", refreshToken = "..." });
}
```

## Passkeys (WebAuthn) as a passwordless option

ASP.NET Core Identity supports passkey (WebAuthn/FIDO2) registration and login as a
built-in option — device-bound biometric/security-key auth instead of a password,
phishing-resistant by construction. Reach for it when the product wants passwordless
login without standing up a full external IdP; it plugs into the same `Identity`
user store rather than replacing it.

## What not to do

- Don't put the signing key in `appsettings.json` even for "just local dev" — habits
  transfer, and a key committed once is compromised forever (rotate immediately if it
  happens).
- Don't make the access token long-lived to avoid implementing refresh — that trades
  a solved problem (rotation) for an unbounded blast radius if a token leaks.
- Don't skip lockout/rate limiting on `/login` — see the rate limiting section in the
  top-level `dotnet-auth` skill.
