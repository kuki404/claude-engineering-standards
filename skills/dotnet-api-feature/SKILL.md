---
name: dotnet-api-feature
description: Use when adding a new endpoint, feature, or CRUD operation to a .NET minimal API backend — scaffolds the vertical-slice folder structure and endpoint pattern.
---

# API feature scaffold

## Structure: one operation = one folder = two files

```
Features/
└── Items/
    ├── ItemsEndpoints.cs        # MapGroup + wires every operation
    ├── Constants/
    │   └── EndpointNames.cs     # route names referenced by CreatedAtRoute
    ├── GetItems/
    │   ├── GetItemsEndpoint.cs
    │   └── GetItemsDtos.cs
    ├── GetItem/
    │   ├── GetItemEndpoint.cs
    │   └── GetItemDtos.cs
    ├── CreateItem/
    │   ├── CreateItemEndpoint.cs
    │   └── CreateItemDtos.cs
    ├── UpdateItem/
    │   ├── UpdateItemEndpoint.cs
    │   └── UpdateItemDtos.cs
    └── DeleteItem/
        └── DeleteItemEndpoint.cs
```

A file's class name matches its filename (`GetItemsEndpoint.cs` contains
`GetItemsEndpoint`, not some other operation's class) — a mismatch here is a strong
signal the file was copy-pasted without finishing the rename.

Ready-to-copy templates for each operation shape are in `assets/`.

## Group wiring

```csharp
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
}
```

## Endpoint signature checklist

Every handler that touches the database or needs the caller's identity takes:

- The request shape, bound via `[AsParameters]` for GET (query/route) or a body
  parameter for POST/PUT.
- `AppDbContext` (or a scoped service that wraps it) — never a generic repository.
- `ICurrentUser` (see `dotnet-auth`) instead of pulling `ClaimsPrincipal` and
  re-parsing claims by hand.
- `CancellationToken ct` — always the last parameter, always threaded to the final
  EF Core call (see `dotnet-efcore`).

```csharp
public static class CreateItemEndpoint
{
    public static void MapCreateItem(this IEndpointRouteBuilder app)
    {
        app.MapPost("/", async (
                CreateItemDto request,
                AppDbContext db,
                ICurrentUser currentUser,
                CancellationToken ct) =>
            {
                var item = new Item
                {
                    Name = request.Name,
                    CategoryId = request.CategoryId,
                    Price = request.Price,
                    Description = request.Description,
                };

                db.Items.Add(item);
                await db.SaveChangesAsync(ct);

                return TypedResults.CreatedAtRoute(
                    new ItemDetailsDto(item.Id, item.Name, item.CategoryId, item.Price, item.Description),
                    EndpointNames.GetItem,
                    new { id = item.Id });
            })
            .RequireAuthorization("ItemsWrite")
            .Produces<ItemDetailsDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem();
    }
}
```

Route names for `CreatedAtRoute` live in one constants class per feature, not as
string literals scattered across files:

```csharp
public static class EndpointNames
{
    public const string GetItem = nameof(GetItem);
}
```

## Validation

Use .NET's built-in minimal API validation — `DataAnnotations` on the request record,
enabled once at startup. No FluentValidation dependency for straightforward shape/range
validation; reach for it only if a rule genuinely needs cross-field or async logic
that attributes can't express.

```csharp
builder.Services.AddValidation();
```

```csharp
public record CreateItemDto(
    [Required, StringLength(ItemConstraints.NameMaxLength)] string Name,
    Guid CategoryId,
    [Range(0.01, 100_000)] decimal Price,
    [Required, StringLength(ItemConstraints.DescriptionMaxLength)] string Description);
```

Note the argument order: `TypedResults.CreatedAtRoute(value, routeName, routeValues)` —
value first. The non-generic `Results.CreatedAtRoute(routeName, routeValues, value)`
puts value *last*. Mixing the two up compiles into the wrong overload with a
confusing error, since `object` route-value anonymous types satisfy almost any
parameter position.

## `TypedResults` + `Produces` metadata

`TypedResults` over `Results` — it's checked at compile time against the declared
return type and produces richer OpenAPI metadata automatically. Every endpoint
declares its response shapes explicitly so generated clients and Swagger UI are
accurate:

```csharp
.Produces<ItemDetailsDto>()
.Produces(StatusCodes.Status404NotFound)
```

## When a vertical slice stops being enough

A slice is the default for CRUD-shaped work inside one bounded context. Reach for
`dotnet-architecture` instead when:
- The feature needs to coordinate across multiple aggregates/entities with real
  domain invariants (not just a multi-table insert).
- Two or more slices are duplicating enough logic that the duplication itself has
  become the maintenance burden — extract a shared domain service, not a generic base
  class.
- The team or domain has grown enough that slices need grouping into modules with
  enforced boundaries (modular monolith).

## Anti-patterns

- A generic `IRepository<T>`/`IUnitOfWork` wrapping `DbContext` — `DbContext` already
  is the repository and unit of work; wrapping it adds indirection without adding
  capability.
- A service layer that only forwards calls to the database with no logic of its own —
  the endpoint handler *is* the application layer here; don't add a hop for its own
  sake.
- A shared `Common`/`Shared` DTO reused across multiple operations "to avoid
  duplication" — request/response shapes for different operations drift
  independently; a shared DTO either grows optional fields for the union of every
  operation's needs, or gets a breaking change every time one operation's needs
  shift under the others.
