# MSA Statistical Analyzer

Standalone Measurement System Analysis application built with .NET 10 and ASP.NET Core Razor Pages.

## Current scope

Phase 1 provides database-backed Dashboard and Study Management features. Users can create, edit, duplicate, search, filter, paginate, view and archive GR&R or AR&R studies. Dashboard KPIs, recent studies and Chart.js visualizations are queried from SQLite rather than demo data.

GR&R and AR&R worksheets, statistical algorithms, Excel import/export, analysis results and report generation remain scheduled for later phases.

## User documentation

- [Hướng dẫn sử dụng tem QR](docs/user-guide/huong-dan-tem-qr.md) (QR labels, in Vietnamese). The feature is off by default (`Qr:Enabled`); printing on real label printers and scanning with real devices are not verified yet (TASK-047).

## Projects

| Project | Purpose |
| --- | --- |
| `MSA.Analyzer.Web` | Razor Pages UI and application startup |
| `MSA.Analyzer.Core` | Models, calculator contracts and result types |
| `MSA.Analyzer.Infrastructure` | EF Core, SQLite and future Excel/repository services |
| `MSA.Analyzer.Tests` | xUnit tests for Core behavior |

## Requirements

- Windows
- .NET 10 SDK
- Visual Studio with .NET 10 support, Cursor, or another C# editor

## Run with .NET CLI

```powershell
cd D:\thuancoder\MSA.StatisticalAnalyzer
dotnet restore
dotnet build
dotnet test
dotnet run --project .\src\MSA.Analyzer.Web
```

Open the HTTP or HTTPS address printed by `dotnet run`. Phase 1 routes include `/`, `/Dashboard`, `/Studies`, `/Studies/Create` and study detail/edit routes. Foundation routes `/GRR`, `/ARR`, and `/Reports` remain available for the following phases.

## Open with Visual Studio

1. Start Visual Studio.
2. Select **Open a project or solution**.
3. Open `D:\thuancoder\MSA.StatisticalAnalyzer\MSA.StatisticalAnalyzer.slnx`.
4. Set `MSA.Analyzer.Web` as the startup project.
5. Press `F5` or `Ctrl+F5`.

## Open with Cursor

1. Select **File > Open Folder**.
2. Open `D:\thuancoder\MSA.StatisticalAnalyzer`.
3. Open the integrated PowerShell terminal.
4. Run `dotnet run --project .\src\MSA.Analyzer.Web`.

## Database

The development connection string is configured as `Data Source=App_Data/msa-analyzer.db`. The app registers `AnalyzerDbContext` through dependency injection and applies pending EF Core migrations on startup. Migrations are additive and the startup process does not delete or recreate an existing database.

The repository includes a local EF tool manifest. Restore and use it with:

```powershell
dotnet tool restore
dotnet tool run dotnet-ef migrations list --project .\src\MSA.Analyzer.Infrastructure --startup-project .\src\MSA.Analyzer.Web
```

## Technology

- .NET 10 / ASP.NET Core Razor Pages
- Entity Framework Core 10 with SQLite
- Math.NET Numerics
- ClosedXML
- Bootstrap 5
- xUnit
- Chart.js 4.5.1 (bundled locally for Dashboard charts)
