using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using RefApp.Api.Data;

namespace RefApp.Api.Shared;

public class AuthOptions
{
    public const string SectionName = "Auth";

    [Required] public string Issuer { get; set; } = "";
    [Required] public string Audience { get; set; } = "";

    /// <summary>
    /// Base64 signing key. Never committed: supply via user-secrets locally and
    /// Key Vault / managed identity in production. In Development only, an ephemeral
    /// key is generated at startup when this is left empty.
    /// </summary>
    public string SigningKey { get; set; } = "";
}

public class JwtBearerOptionsSetup(IOptions<AuthOptions> authOptions, IHostEnvironment env)
    : IConfigureNamedOptions<JwtBearerOptions>
{
    public void Configure(string? name, JwtBearerOptions options) => Configure(options);

    public void Configure(JwtBearerOptions options)
    {
        var auth = authOptions.Value;

        options.MapInboundClaims = false;
        options.RequireHttpsMetadata = !env.IsDevelopment();
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = auth.Issuer,
            ValidAudience = auth.Audience,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(auth.SigningKey)),
            ClockSkew = TimeSpan.FromSeconds(30)
        };
    }
}

public interface ICurrentUser
{
    string Id { get; }
}

public class CurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public string Id =>
        accessor.HttpContext?.User.FindFirstValue(JwtRegisteredClaimNames.Sub)
        ?? throw new InvalidOperationException("No authenticated user in context.");
}

public class TokenService(IOptions<AuthOptions> authOptions)
{
    public string CreateAccessToken(string userId, string scope)
    {
        var auth = authOptions.Value;
        var handler = new JsonWebTokenHandler();
        var key = new SymmetricSecurityKey(Convert.FromBase64String(auth.SigningKey));

        return handler.CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([
                new Claim(JwtRegisteredClaimNames.Sub, userId),
                new Claim("scope", scope)
            ]),
            Expires = DateTime.UtcNow.AddMinutes(15),
            Issuer = auth.Issuer,
            Audience = auth.Audience,
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
        });
    }
}

// Resource-based authorization: scope alone must not let one user edit another's item.
public class ItemOwnerRequirement : IAuthorizationRequirement;

public class ItemOwnerHandler : AuthorizationHandler<ItemOwnerRequirement, Item>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context, ItemOwnerRequirement requirement, Item resource)
    {
        var userId = context.User.FindFirstValue(JwtRegisteredClaimNames.Sub);

        if (userId is not null && userId == resource.OwnerId)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
