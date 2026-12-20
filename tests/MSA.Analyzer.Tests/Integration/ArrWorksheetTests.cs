using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Tests.Integration;

public sealed class ArrWorksheetTests
{
    [Fact]
    public async Task SavesPartialDecisionsAndReferencesWithStudyIsolationAndLifecycleGuards()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options;
        await using var db = new AnalyzerDbContext(options);
        await db.Database.MigrateAsync();
        var studies = new StudyService(db);
        var worksheet = new ArrWorksheetService(db);
        var request = new StudySaveRequest
        {
            ModelCode = "ARR", ProcessCode = "CHECK", ProcessName = "Attribute Worksheet",
            Type = StudyType.Arr, AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement,
            NumberOfParts = 2, NumberOfAppraisers = 2, NumberOfTrials = 2
        };
        var id = await studies.CreateAsync(request);
        var other = await studies.CreateAsync(request);
        var initial = await worksheet.LoadAsync(id, 1, default);
        var fields = BlankFields(initial);
        fields["assessment.1.1.1"] = ["OK", "NG"];
        await Assert.ThrowsAsync<StudyOperationException>(() =>
            worksheet.SaveAsync(id, 1, initial.Study.ConcurrencyToken, fields, default));
        fields["assessment.1.1.1"] = ["OK"];
        fields["assessment.3.1.1"] = ["NG"];
        await Assert.ThrowsAsync<StudyOperationException>(() =>
            worksheet.SaveAsync(id, 1, initial.Study.ConcurrencyToken, fields, default));
        fields.Remove("assessment.3.1.1");
        fields["reference.2"] = ["Other"];
        await Assert.ThrowsAsync<StudyOperationException>(() =>
            worksheet.SaveAsync(id, 1, initial.Study.ConcurrencyToken, fields, default));
        Assert.Empty((await worksheet.LoadAsync(id, 1, default)).Values);

        fields["reference.1"] = ["OK"];
        fields["reference.2"] = ["NG"];
        fields["assessment.2.2.2"] = ["NG"];
        await worksheet.SaveAsync(id, 1, initial.Study.ConcurrencyToken, fields, default);
        var saved = await worksheet.LoadAsync(id, 1, default);
        Assert.Equal(4, saved.Values.Count);
        Assert.True(saved.Values["reference.1"]);
        Assert.False(saved.Values["reference.2"]);
        Assert.False(saved.Values["assessment.2.2.2"]);
        Assert.Equal(initial.Study.DatasetVersion + 1, saved.Study.DatasetVersion);
        Assert.NotEqual(initial.Study.ConcurrencyToken, saved.Study.ConcurrencyToken);
        Assert.Empty((await worksheet.LoadAsync(other, 1, default)).Values);
        await worksheet.SaveAsync(id, 1, saved.Study.ConcurrencyToken, fields, default);
        Assert.Equal(saved.Study.ConcurrencyToken, (await worksheet.LoadAsync(id, 1, default)).Study.ConcurrencyToken);
        await Assert.ThrowsAsync<StudyOperationException>(() =>
            worksheet.SaveAsync(id, 1, initial.Study.ConcurrencyToken, fields, default));

        request.NumberOfParts = 1;
        await Assert.ThrowsAsync<StudyOperationException>(() => studies.UpdateAsync(id, request, saved.Study.ConcurrencyToken));
        request.NumberOfParts = 2;
        request.Type = StudyType.Grr;
        request.AnalysisMethod = AnalysisMethodCatalog.BalancedCrossedAnova;
        await Assert.ThrowsAsync<StudyOperationException>(() => studies.UpdateAsync(id, request, saved.Study.ConcurrencyToken));
        var copy = await studies.DuplicateAsync(id);
        Assert.Empty((await worksheet.LoadAsync(copy, 1, default)).Values);

        await db.ExecuteSqlRawInWriteTransactionAsync("""
            CREATE TRIGGER reject_reference BEFORE UPDATE ON ArrReferences
            BEGIN SELECT RAISE(ABORT, 'rollback fixture'); END
            """);
        fields["assessment.1.1.1"] = [""];
        fields["assessment.2.2.2"] = ["OK"];
        fields["reference.1"] = ["NG"];
        fields["reference.2"] = [""];
        await Assert.ThrowsAsync<StudyOperationException>(() =>
            worksheet.SaveAsync(id, 1, saved.Study.ConcurrencyToken, fields, default));
        var rolledBack = await worksheet.LoadAsync(id, 1, default);
        Assert.Equal(saved.Values.OrderBy(x => x.Key), rolledBack.Values.OrderBy(x => x.Key));
        Assert.Equal(saved.Study.ConcurrencyToken, rolledBack.Study.ConcurrencyToken);
        Assert.Equal(saved.Study.DatasetVersion, rolledBack.Study.DatasetVersion);
        await db.ExecuteSqlRawInWriteTransactionAsync("DROP TRIGGER reject_reference");
        await worksheet.SaveAsync(id, 1, saved.Study.ConcurrencyToken, fields, default);
        var retried = await worksheet.LoadAsync(id, 1, default);
        Assert.Equal(2, retried.Values.Count);
        Assert.False(retried.Values["reference.1"]);
        Assert.True(retried.Values["assessment.2.2.2"]);
        await studies.ArchiveAsync(id, retried.Study.ConcurrencyToken);
        var archived = await worksheet.LoadAsync(id, 1, default);
        Assert.True(archived.Study.IsArchived);
        await Assert.ThrowsAsync<StudyOperationException>(() =>
            worksheet.SaveAsync(id, 1, archived.Study.ConcurrencyToken, fields, default));
    }

    private static Dictionary<string, string[]> BlankFields(ArrWorksheet page) =>
        Enumerable.Range(page.FirstPart, page.LastPart - page.FirstPart + 1)
            .SelectMany(part => page.Cells(part).Select(cell => cell.FormKey).Append(ArrWorksheet.ReferenceKey(part)))
            .ToDictionary(key => key, _ => new[] { "" });
}
