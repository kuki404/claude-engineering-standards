# Project setup

## Solution-wide build settings

`Directory.Build.props` at the solution root — set once, applies to every project:

```xml
<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>
  </PropertyGroup>
</Project>
```

`TreatWarningsAsErrors` is the one that actually changes behavior over time — nullable
warnings and EF Core's own analyzer warnings stop being background noise and start
blocking the build, which is the only reliable way they get fixed.

## Central Package Management

Pin every package version in one file instead of scattering versions across
`.csproj` files that drift apart. `Directory.Packages.props` at the solution root:

```xml
<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
  </PropertyGroup>
  <ItemGroup>
    <PackageVersion Include="Microsoft.EntityFrameworkCore.Relational" Version="10.0.11" />
    <PackageVersion Include="Npgsql.EntityFrameworkCore.PostgreSQL" Version="10.0.3" />
    <PackageVersion Include="Microsoft.AspNetCore.Authentication.JwtBearer" Version="10.0.11" />
    <PackageVersion Include="Microsoft.AspNetCore.OpenApi" Version="10.0.11" />
    <PackageVersion Include="Microsoft.Extensions.Caching.Hybrid" Version="10.9.0" />
  </ItemGroup>
</Project>
```

Individual projects then reference without a version:

```xml
<PackageReference Include="Microsoft.EntityFrameworkCore.Relational" />
```

## Version baseline

Verified working together on .NET 10 (SDK 10.0.302), building clean with
`TreatWarningsAsErrors`:

| Package | Version |
|---|---|
| `Microsoft.EntityFrameworkCore.*` / `Microsoft.AspNetCore.*` | `10.0.11` |
| `Npgsql.EntityFrameworkCore.PostgreSQL` | `10.0.3` |
| `Microsoft.Extensions.Caching.Hybrid` | `10.9.0` |
| `Microsoft.Extensions.Http.Resilience` | `10.9.0` |
| `Microsoft.IdentityModel.JsonWebTokens` | `8.22.0` |
| `Azure.Identity` | `1.21.0` |
| Aspire (`Aspire.Hosting.*`, `Aspire.Npgsql.*`) | `13.4.6` |
| `OpenTelemetry.Instrumentation.*` | `1.17.0` |
| `xunit.v3` | `4.0.0` |
| `Testcontainers.PostgreSql` | `4.14.0` |
| `Respawn` | `7.0.0` |
| `Shouldly` / `AwesomeAssertions` | `4.3.0` / `9.5.0` |

**These are a snapshot, not a pin to copy forever.** Check current versions before
starting a new project rather than inheriting whatever an old template had:

```bash
dotnet list package --outdated
```

The ASP.NET Core and EF Core patch stream (`10.0.x`) carries security fixes. A
template or sample pinned to an early patch like `10.0.1` is not "stable, don't
touch" — it's missing every fix shipped since. Treat a stale patch pin as a finding,
not a decision.

**Don't jump to `11.0.0-preview.*`** for production work — .NET 11 previews exist on
NuGet alongside the .NET 10 stable stream, and a wildcard or "latest" version
selector can silently drag them in. Pin explicit stable versions.

## Solution format

`.slnx` (the XML solution format) over the legacy `.sln` for new solutions — it's
readable, diffs cleanly, and is supported by the current SDK and IDEs:

```xml
<Solution>
  <Folder Name="/src/">
    <Project Path="src/Api/Api.csproj" />
    <Project Path="src/AppHost/AppHost.csproj" />
    <Project Path="src/ServiceDefaults/ServiceDefaults.csproj" />
  </Folder>
</Solution>
```

## Baseline project layout

```
├── Directory.Build.props
├── Directory.Packages.props
├── App.slnx
├── docs/adr/                     # architecture decision records
└── src/
    ├── App.Api/                  # minimal API, vertical slices
    ├── App.AppHost/              # Aspire orchestration
    └── App.ServiceDefaults/      # OTel, health checks, resilience
```

Aspire (`AppHost` + `ServiceDefaults`) is the default for anything with more than one
resource — it gives local orchestration, service discovery, and the dashboard for
free. Skip it for a genuinely single-process service with no dependencies to
orchestrate; in that case fold the OpenTelemetry and health-check wiring from
`dotnet-observability` directly into the API project instead.
