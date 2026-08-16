---
name: dotnet-architecture
description: Use when starting a new .NET backend project, making an architectural decision, choosing between structural styles, or writing an ADR.
---

# Architecture

## Default: vertical slice monolith

Unless the requirements below say otherwise, the default is a single deployable
vertical-slice API (see `dotnet-api-feature`). Most projects never outgrow this.
Reaching for a modular monolith or microservices before there's a concrete pressure
forcing it is the more common failure mode than staying with a monolith too long —
it adds real operational cost (deployment complexity, network calls where a method
call used to be, distributed debugging) that has to be paid back with a benefit the
project doesn't have yet.

## Starting a new project

[references/project-setup.md](references/project-setup.md) has the baseline:
`Directory.Build.props`, Central Package Management, a verified current version
matrix, the `.slnx` solution format, and the standard folder layout. Check package
versions there before scaffolding — inheriting an old template's stale patch pins
means starting a new project already missing security fixes.

## From requirements to architectural characteristics

Functional requirements describe behavior; architectural characteristics
(non-functional requirements) describe qualities the system must have, and they're
rarely stated explicitly — they have to be inferred from context:

| Requirement signal | Architectural characteristic | Design consequence |
|---|---|---|
| "Expecting a burst of traffic during the event" | Scalability | Stateless services, horizontal scale-out, caching (`dotnet-caching`) |
| "We store payment/card details" | Security | Stricter auth, encryption at rest, audit logging, narrower scope of trust |
| "6-month deadline, limited budget" | Simplicity | Fewer moving parts — favors the monolith default, not microservices |
| "1,000 transactions/second" | Performance | Query optimization (`dotnet-efcore`), caching, likely async/queued processing for anything not on the critical path |
| "System must stay up during partial outages" | Reliability/availability | Health checks, retries/resilience, graceful degradation |
| "New engineers must ramp quickly" | Modularity/testability | Clear slice boundaries, integration tests per slice (`dotnet-testing`) |

Ask which of these actually apply before picking a structural style — the style
should follow from the characteristics the project actually needs, not from what
looks impressive.

## Structural styles

| Style | Partitioning | Deployment | Pick it when |
|---|---|---|---|
| N-tier / layered | Technical (API/Business/Data) | Monolith | Rarely the right default for a new project — prone to tight coupling ("big ball of mud") as it grows; mentioned for recognition, not recommended |
| Clean/Onion | Technical, but dependencies point inward to the domain | Monolith | Domain logic is complex enough to need isolating from frameworks/infrastructure; costs more upfront design |
| **Vertical Slice** | By feature | Monolith | **Default.** CRUD-and-business-logic APIs where each operation is largely self-contained |
| Modular Monolith | By domain module | Monolith | Multiple real bounded domains in one team/codebase, need enforced boundaries without paying for network calls between them |
| Microservices | By domain | Distributed | Independent scaling needs or independent deploy cycles per domain actually exist — not "in case we need it later" |

## Architecture Decision Records

Write an ADR for a decision that would be expensive to reverse or non-obvious to a
future reader — not for routine implementation choices. Template in
`assets/adr-template.md`; convention: `docs/adr/NNNN-lowercase-title.md`, numbered
sequentially.

Status flow: `Proposed` → `Accepted` (add `Request for Comment` as an earlier stage
only if the team has a real review process to put it through). **Never edit an
existing ADR's decision after it's accepted** — architecture changes get a new ADR
that supersedes the old one, so the sequence stays a true chronological record of
what was decided and why, including decisions later reversed.

## Reference repositories

See [references/reference-repos.md](references/reference-repos.md) for real, larger
codebases demonstrating each style in depth, with specifically what to look at in
each one.
