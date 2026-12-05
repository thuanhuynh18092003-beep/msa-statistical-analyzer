# Architecture overview

MSA Statistical Analyzer uses a small layered ASP.NET Core architecture.

- `MSA.Analyzer.Web` owns Razor Pages, presentation concerns and application startup.
- `MSA.Analyzer.Core` owns statistical input models, result contracts and calculator interfaces.
- `MSA.Analyzer.Infrastructure` owns EF Core, SQLite, Excel integration and future repositories.
- `MSA.Analyzer.Tests` verifies Core behavior and will host later integration tests.

Phase 1 introduces `IStudyService` and `IDashboardService` contracts in Core with EF Core implementations in Infrastructure. Razor Page models depend only on these interfaces. Study writes use transactions, server-side validation and optimistic concurrency tokens.

Dependency direction is Web to Core and Infrastructure, Infrastructure to Core, and Tests to Core. Core has no dependency on presentation or persistence.
