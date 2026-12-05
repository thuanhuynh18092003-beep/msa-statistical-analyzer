using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Tests.Integration;

public sealed class ArrAnalysisTests
{
    [Fact]
    public async Task SavedSnapshotIsRequiredAndResultsAreImmutableAndScoped()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        var studies = new StudyService(db);
        var id = await studies.CreateAsync(new StudySaveRequest
        {
            Type = StudyType.Arr, ModelCode = "ARR", ProcessCode = "QC", ProcessName = "Analysis",
            AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement, NumberOfParts = 2,
            NumberOfAppraisers = 2, NumberOfTrials = 1
        });
        var worksheet = new ArrWorksheetService(db);
        var analysis = new ArrAnalysisService(db, worksheet, new AttributeAgreementCalculator());
        var initial = (await worksheet.LoadAsync(id, 1, default)).Study;
        await Assert.ThrowsAsync<StudyOperationException>(() => analysis.AnalyzeAsync(id, initial.ConcurrencyToken, initial.DatasetVersion, default));
        var fields = new Dictionary<string, string[]>
        {
            ["reference.1"] = ["OK"], ["reference.2"] = ["NG"],
            ["assessment.1.1.1"] = ["OK"], ["assessment.1.2.1"] = ["OK"],
            ["assessment.2.1.1"] = ["NG"], ["assessment.2.2.1"] = ["NG"]
        };
        await worksheet.SaveAsync(id, 1, initial.ConcurrencyToken, fields, default);
        var current = (await worksheet.LoadAsync(id, 1, default)).Study;
        await Assert.ThrowsAsync<StudyOperationException>(() => analysis.AnalyzeAsync(id, initial.ConcurrencyToken, initial.DatasetVersion, default));
        var run = await analysis.AnalyzeAsync(id, current.ConcurrencyToken, current.DatasetVersion, default);
        Assert.Equal(run, await analysis.AnalyzeAsync(id, current.ConcurrencyToken, current.DatasetVersion, default));
        var view = (await analysis.GetAsync(id, run, default))!;
        Assert.Equal(1d, view.Result.FleissKappa);
        Assert.Equal(1d, view.Result.Kappa);
        Assert.Null(view.Result.FleissConfidence95);
        Assert.False(view.IsHistorical);
        Assert.Null(await analysis.GetAsync(await studies.DuplicateAsync(id), run, default));
        Assert.Equal(current.ConcurrencyToken, (await worksheet.LoadAsync(id, 1, default)).Study.ConcurrencyToken);
        fields["assessment.1.1.1"] = ["NG"];
        await worksheet.SaveAsync(id, 1, current.ConcurrencyToken, fields, default);
        var historical = (await analysis.GetAsync(id, run, default))!;
        Assert.True(historical.IsHistorical);
        Assert.Equal(view.Run.Payload, historical.Run.Payload);
        var updated = (await worksheet.LoadAsync(id, 1, default)).Study;
        await studies.ArchiveAsync(id, updated.ConcurrencyToken);
        var archived = (await worksheet.LoadAsync(id, 1, default)).Study;
        await Assert.ThrowsAsync<StudyOperationException>(() => analysis.AnalyzeAsync(id, archived.ConcurrencyToken, archived.DatasetVersion, default));
        Assert.Single(await db.ArrAnalysisRuns.ToListAsync());
    }
}
