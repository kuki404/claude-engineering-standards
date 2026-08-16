# Reference repositories

Larger, real codebases worth pulling up when a pattern needs more depth than a
single example can show. Each is a genuinely maintained open-source project — read
the specific area noted, not the whole repo.

## [dotnet/eShop](https://github.com/dotnet/eShop)

Cloud-native e-commerce reference covering the full breadth: modular monolith →
service decomposition, Aspire orchestration, resilience with Polly, API gateway
patterns, identity/auth, event-driven communication between services. Look here for:
how Aspire wires multiple services together in practice, and how resilience
(`AddStandardResilienceHandler`) is applied consistently across service-to-service
calls.

## [kgrzybek/modular-monolith-with-ddd](https://github.com/kgrzybek/modular-monolith-with-ddd)

Production-grade modular monolith with DDD: clear module boundaries, event-driven
communication *between* modules (not just services), CQRS, vertical slicing inside
each module. Look here for: how to draw and enforce module boundaries before a
project is forced into microservices by team growth, and how modules communicate
without direct references to each other's internals.

## [evolutionary-architecture-by-example](https://github.com/evolutionary-architecture/evolutionary-architecture-by-example)

Walks the same application through successive stages: simple → modular separation →
microservices → DDD. Look here for: a concrete worked example of *when* and *how* to
migrate from one structural style to the next, which is the harder question than
picking a style on day one.

## [fullstackhero/dotnet-starter-kit](https://github.com/fullstackhero/dotnet-starter-kit)

Modular monolith starter kit with multitenancy, CQRS via MediatR, both a Web API and
a Blazor client. Look here for: multitenancy patterns if a project needs
per-tenant data isolation, and a worked example of CQRS with MediatR for the cases
where a slice's write-side logic genuinely benefits from separating command
handling from the endpoint.

## [jbogard/ContosoUniversityDotNetCore-Pages](https://github.com/jbogard/ContosoUniversityDotNetCore-Pages)

A vertical-slice reference application (students/courses/departments domain).
Look here for: a second worked example of vertical slice organization at a larger
scale than a starter template, useful when a slice's internal structure needs a
model to follow for a more complex domain.
