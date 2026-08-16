using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using RefApp.Api.Data;
using RefApp.Api.Shared;

namespace RefApp.Api.Features.Items;

public static class EndpointNames
{
    public const string GetItem = nameof(GetItem);
}

// ---- DTOs ----
public record GetItemsRequest(int PageSize = 20, string? Name = null, Guid? Cursor = null);
public record ItemSummaryDto(Guid Id, string Name, string Category, decimal Price);
public record ItemsPageDto(IReadOnlyList<ItemSummaryDto> Data, Guid? NextCursor);
public record ItemDetailsDto(Guid Id, string Name, string Description, decimal Price, Guid CategoryId, string OwnerId);

public record CreateItemDto(
    [Required, StringLength(ItemConstraints.NameMaxLength)] string Name,
    [Required, StringLength(ItemConstraints.DescriptionMaxLength)] string Description,
    [Range(0.01, 100_000)] decimal Price,
    Guid CategoryId);

public record UpdateItemDto(
    [Required, StringLength(ItemConstraints.NameMaxLength)] string Name,
    [Required, StringLength(ItemConstraints.DescriptionMaxLength)] string Description,
    [Range(0.01, 100_000)] decimal Price);

public static class ItemsEndpoints
{
    public static void MapItems(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/items");

        group.MapGetItems();
        group.MapGetItem();
        group.MapCreateItem();
        group.MapUpdateItem();
        group.MapDeleteItem();
    }

    // GET /items — keyset pagination, projection, ILike, clamped page size. Public.
    private static void MapGetItems(this IEndpointRouteBuilder app)
    {
        app.MapGet("/", async (
                [AsParameters] GetItemsRequest request,
                AppDbContext db,
                CancellationToken ct) =>
            {
                var pageSize = Math.Clamp(request.PageSize, 1, 100);

                var query = db.Items.OrderBy(i => i.Id).AsQueryable();

                if (!string.IsNullOrWhiteSpace(request.Name))
                {
                    query = query.Where(i => EF.Functions.ILike(i.Name, $"%{request.Name}%"));
                }

                if (request.Cursor is { } after)
                {
                    query = query.Where(i => i.Id > after);
                }

                var page = await query
                    .Take(pageSize + 1)
                    .Select(i => new ItemSummaryDto(i.Id, i.Name, i.Category!.Name, i.Price))
                    .AsNoTracking()
                    .ToListAsync(ct);

                var hasNext = page.Count > pageSize;
                var data = hasNext ? page[..pageSize] : page;

                return TypedResults.Ok(new ItemsPageDto(data, hasNext ? data[^1].Id : null));
            })
            .AllowAnonymous()
            .Produces<ItemsPageDto>();
    }

    // GET /items/{id} — HybridCache with tags. Public.
    private static void MapGetItem(this IEndpointRouteBuilder app)
    {
        app.MapGet("/{id:guid}", async Task<IResult> (
                Guid id,
                AppDbContext db,
                HybridCache cache,
                CancellationToken ct) =>
            {
                var dto = await cache.GetOrCreateAsync(
                    $"item:{id}",
                    async token => await db.Items
                        .Where(i => i.Id == id)
                        .Select(i => new ItemDetailsDto(
                            i.Id, i.Name, i.Description, i.Price, i.CategoryId, i.OwnerId))
                        .FirstOrDefaultAsync(token),
                    tags: ["items", $"item:{id}"],
                    cancellationToken: ct);

                return dto is null ? TypedResults.NotFound() : TypedResults.Ok(dto);
            })
            .AllowAnonymous()
            .WithName(EndpointNames.GetItem)
            .Produces<ItemDetailsDto>()
            .Produces(StatusCodes.Status404NotFound);
    }

    // POST /items — tracked write (audit interceptor runs), cache invalidation.
    private static void MapCreateItem(this IEndpointRouteBuilder app)
    {
        app.MapPost("/", async Task<IResult> (
                CreateItemDto request,
                AppDbContext db,
                HybridCache cache,
                ICurrentUser currentUser,
                CancellationToken ct) =>
            {
                var item = new Item
                {
                    Name = request.Name,
                    Description = request.Description,
                    Price = request.Price,
                    CategoryId = request.CategoryId,
                    OwnerId = currentUser.Id
                };

                db.Items.Add(item);
                await db.SaveChangesAsync(ct);

                await cache.RemoveByTagAsync("items", ct);

                return TypedResults.CreatedAtRoute(
                    new ItemDetailsDto(item.Id, item.Name, item.Description, item.Price, item.CategoryId, item.OwnerId),
                    EndpointNames.GetItem,
                    new { id = item.Id });
            })
            .RequireAuthorization("ItemsWrite")
            .Produces<ItemDetailsDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem();
    }

    // PUT /items/{id} — resource-based ownership check, then tracked update.
    private static void MapUpdateItem(this IEndpointRouteBuilder app)
    {
        app.MapPut("/{id:guid}", async Task<IResult> (
                Guid id,
                UpdateItemDto request,
                AppDbContext db,
                HybridCache cache,
                IAuthorizationService authorization,
                ClaimsPrincipalAccessor user,
                CancellationToken ct) =>
            {
                var item = await db.Items.FirstOrDefaultAsync(i => i.Id == id, ct);
                if (item is null)
                {
                    return TypedResults.NotFound();
                }

                var authResult = await authorization.AuthorizeAsync(
                    user.Principal, item, new ItemOwnerRequirement());

                if (!authResult.Succeeded)
                {
                    return TypedResults.Forbid();
                }

                item.Name = request.Name;
                item.Description = request.Description;
                item.Price = request.Price;

                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateConcurrencyException)
                {
                    return TypedResults.Conflict();
                }

                await cache.RemoveByTagAsync($"item:{id}", ct);
                await cache.RemoveByTagAsync("items", ct);

                return TypedResults.NoContent();
            })
            .RequireAuthorization("ItemsWrite")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound);
    }

    // DELETE /items/{id} — set-based delete scoped to owner, row count decides 404.
    private static void MapDeleteItem(this IEndpointRouteBuilder app)
    {
        app.MapDelete("/{id:guid}", async Task<IResult> (
                Guid id,
                AppDbContext db,
                HybridCache cache,
                ICurrentUser currentUser,
                CancellationToken ct) =>
            {
                var rows = await db.Items
                    .Where(i => i.Id == id && i.OwnerId == currentUser.Id)
                    .ExecuteDeleteAsync(ct);

                if (rows == 0)
                {
                    return TypedResults.NotFound();
                }

                await cache.RemoveByTagAsync($"item:{id}", ct);
                await cache.RemoveByTagAsync("items", ct);

                return TypedResults.NoContent();
            })
            .RequireAuthorization("ItemsWrite")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound);
    }
}

public class ClaimsPrincipalAccessor(IHttpContextAccessor accessor)
{
    public System.Security.Claims.ClaimsPrincipal Principal =>
        accessor.HttpContext?.User ?? new System.Security.Claims.ClaimsPrincipal();
}
