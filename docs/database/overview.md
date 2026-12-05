# Database foundation

Development persistence uses SQLite through Entity Framework Core 10. The configured connection is `Data Source=App_Data/msa-analyzer.db`.

`AnalyzerDbContext` stores `AnalysisStudy`, `StudyConfiguration` and `ReportRecord` data. Study codes have a case-insensitive unique index. Workflow fields, soft archive, dataset version and a concurrency token are persisted with each study. Report metadata is linked through a restricted foreign key so study deletion cannot remove report history.

The application applies pending migrations on startup. It does not call `EnsureDeleted` or recreate an existing database.

Example migration workflow:

```powershell
dotnet tool restore
dotnet tool run dotnet-ef migrations add MigrationName --project .\src\MSA.Analyzer.Infrastructure --startup-project .\src\MSA.Analyzer.Web
dotnet tool run dotnet-ef database update --project .\src\MSA.Analyzer.Infrastructure --startup-project .\src\MSA.Analyzer.Web
```
