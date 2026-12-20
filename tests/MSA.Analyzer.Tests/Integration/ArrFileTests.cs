using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Tests.Integration;

public sealed class ArrFileTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FileRoundTripPreservesKeysAndBlankDecisions(bool xlsx)
    {
        var service = new ArrFileService();
        using var stream = new MemoryStream();
        await service.WriteAsync(stream, xlsx, ArrFileService.TemplateAsync(), default);
        stream.Position = 0;
        var parsed = service.Read(stream, stream.Length, xlsx ? "template.xlsx" : "template.csv");
        Assert.Empty(parsed.Issues);
        Assert.Collection(parsed.Rows,
            row => Assert.Equal(new ArrFileRow(2, new(1), null), row),
            row => Assert.Equal(new ArrFileRow(3, new(1, 1, 1), null), row));
    }

    [Fact]
    public async Task PreviewAndImportProtectSnapshotAndRollBackMixedWrites()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options;
        await using var db = new AnalyzerDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var id = await new StudyService(db).CreateAsync(new()
        {
            ModelCode = "ARR", ProcessCode = "IMPORT", ProcessName = "ARR import", Type = StudyType.Arr,
            AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement, NumberOfParts = 1,
            NumberOfAppraisers = 1, NumberOfTrials = 1
        });
        var fileService = new ArrFileService();
        ArrFileData Read(string body)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes("RecordType,PartId,AppraiserId,Trial,Decision\n" + body));
            return fileService.Read(stream, stream.Length, "input.csv");
        }

        var service = new ArrWorksheetService(db);
        var initial = (await service.LoadAsync(id, 1, default)).Study;
        var duplicate = await service.PreviewAsync(id, initial.ConcurrencyToken, Read("Reference,1,,,\nReference,1,,,OK"), default);
        Assert.Contains(duplicate.Issues, issue => issue.Line == 3);
        var file = Read("Reference,1,,,NG\nAssessment,1,1,1,OK");
        var preview = await service.PreviewAsync(id, initial.ConcurrencyToken, file, default);
        Assert.Equal(2, preview.Added);
        Assert.Empty((await service.LoadAsync(id, 1, default)).Values);
        await db.ExecuteSqlRawInWriteTransactionAsync("""
            CREATE TRIGGER arr_reject BEFORE INSERT ON ArrReferences
            BEGIN SELECT RAISE(ABORT, 'test rollback'); END
            """);
        await Assert.ThrowsAsync<StudyOperationException>(() => service.ImportAsync(id, preview.Token, file, false, default));
        Assert.Empty((await service.LoadAsync(id, 1, default)).Values);
        Assert.Equal(initial.ConcurrencyToken, (await service.LoadAsync(id, 1, default)).Study.ConcurrencyToken);
        await db.ExecuteSqlRawInWriteTransactionAsync("DROP TRIGGER arr_reject");
        await service.ImportAsync(id, preview.Token, file, false, default);

        var current = (await service.LoadAsync(id, 1, default)).Study;
        Assert.Equal(initial.DatasetVersion + 1, current.DatasetVersion);
        Assert.True((await service.GetSummaryAsync(id, default)).IsReady);
        await Assert.ThrowsAsync<StudyOperationException>(() => service.ImportAsync(id, preview.Token, file, true, default));
        var conflict = Read("Reference,1,,,OK\nAssessment,1,1,1,");
        var pending = await service.PreviewAsync(id, current.ConcurrencyToken, conflict, default);
        Assert.Equal(1, pending.Conflicts);
        Assert.Equal(1, pending.Skipped);
        await service.ImportAsync(id, pending.Token, conflict, false, default);
        Assert.Equal(current.ConcurrencyToken, (await service.LoadAsync(id, 1, default)).Study.ConcurrencyToken);
        db.ChangeTracker.Clear();
        await service.ImportAsync(id, pending.Token, conflict, true, default);
        var updated = await service.LoadAsync(id, 1, default);
        Assert.Equal(current.DatasetVersion + 1, updated.Study.DatasetVersion);
        Assert.True(updated.Values["reference.1"]);
        Assert.True(updated.Values["assessment.1.1.1"]);
        await db.ExecuteSqlRawInWriteTransactionAsync("UPDATE ArrReferences SET IsAccepted=2");
        var corrupt = await service.GetSummaryAsync(id, default);
        Assert.Equal(1, corrupt.InvalidReferences);
        Assert.Equal(1, corrupt.MissingReferences);
        Assert.False(corrupt.IsReady);
    }
}
