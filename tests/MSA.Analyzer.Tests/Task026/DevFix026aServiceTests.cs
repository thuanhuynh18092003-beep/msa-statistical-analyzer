using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Tests.Task026;

/// <summary>
/// DEV-FIX-026A: test cho các mutant còn sống ở QC-TASK-026 trong <see cref="ReportVersionService"/>.
/// <list type="bullet">
/// <item>M109: Study đã lưu trữ không được đặt <see cref="StudyStatus.Reported"/>.</item>
/// <item>M130, M131: các kiểm tra lại trong giao dịch (§5 bước 4). Một tiến trình khác ghi vào CSDL trong lúc tệp đang được dựng
/// được mô phỏng bằng một kết nối SQLite riêng, ghi từ trong renderer (ngoài khóa theo Study của service), đúng khoảng thời gian
/// giữa bước 2 (tính số) và bước 4 (giao dịch). Khóa theo Study trong một tiến trình không che được trường hợp này.</item>
/// </list>
/// </summary>
[Collection(Task026Collection.Name)]
public sealed class DevFix026aServiceTests
{
    private static string Sql(Guid id) => id.ToString().ToUpperInvariant();

    private static async Task ExecuteAsync(Task026Database database, string sql)
    {
        await using var other = new SqliteConnection(database.ConnectionString);
        await other.OpenAsync();
        Assert.Equal(1, await Task026Data.ExecuteAsync(other, sql));
    }

    // ---------- M109 ----------

    [Fact]
    public async Task ArchivedStudyWithCurrentRun_IsNotSetToReported()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var (study, run) = await Task026Data.GrrWithRunAsync(db, "ARCH-CUR");
        // Lưu trữ qua StudyService luôn đổi ConcurrencyToken nên run thành lịch sử; ở đây Study đã lưu trữ mà run vẫn hiện hành
        // (dữ liệu nhập/khôi phục trực tiếp), để kiểm riêng điều kiện "Study chưa lưu trữ" của R5.
        await ExecuteAsync(database, $"UPDATE AnalysisStudies SET IsArchived = 1 WHERE Id = '{Sql(study)}'");
        var before = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == study);
        Assert.True(before.IsArchived);
        Assert.Equal(StudyStatus.Analyzed, before.Status);
        Assert.False((await new GrrWorksheetService(db).GetAnalysisAsync(study, run, default))!.IsHistorical);

        var issued = (await Task026Data.Service(db, new DelegateRenderer()).IssueAsync("grr", study, run, "pdf", default))!;
        var record = await db.ReportRecords.AsNoTracking().SingleAsync(x => x.Id == issued.Id);
        Assert.False(record.RunWasHistorical);
        var after = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == study);
        Assert.Equal((StudyStatus.Analyzed, before.ConcurrencyToken, before.UpdatedAtUtc, true),
            (after.Status, after.ConcurrencyToken, after.UpdatedAtUtc, after.IsArchived));

        // Đối chứng: cùng tình huống nhưng Study chưa lưu trữ thì được đặt Reported.
        var (active, activeRun) = await Task026Data.GrrWithRunAsync(db, "ARCH-ACT");
        await Task026Data.Service(db, new DelegateRenderer()).IssueAsync("grr", active, activeRun, "pdf", default);
        Assert.Equal(StudyStatus.Reported, (await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == active)).Status);
    }

    // ---------- M130 ----------

    [Fact]
    public async Task StudyCodeChangedWhileRendering_IsDetectedInTransaction_AndFileIsRenderedAgainWithNewCode()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var (study, run) = await Task026Data.GrrWithRunAsync(db, "CODE-OLD");
        var codes = new List<string>();
        var renderer = new DelegateRenderer((_, stamp, _) =>
        {
            codes.Add(stamp.ReportCode);
            if (codes.Count == 1) ExecuteAsync(database, $"UPDATE AnalysisStudies SET Code = 'CODE-NEW' WHERE Id = '{Sql(study)}'").GetAwaiter().GetResult();
            return System.Text.Encoding.UTF8.GetBytes(stamp.ReportCode);
        });

        var issued = (await Task026Data.Service(db, renderer).IssueAsync("grr", study, run, "xlsx", default))!;
        Assert.Equal(["CODE-OLD-BC001", "CODE-NEW-BC001"], codes);
        Assert.Equal("CODE-NEW-BC001", issued.ReportCode);
        Assert.Equal("CODE-NEW-BC001.xlsx", issued.FileName);
        var record = await db.ReportRecords.AsNoTracking().SingleAsync(x => x.StudyId == study);
        Assert.Equal(("CODE-NEW-BC001", 1), (record.ReportCode, record.ReportVersion));
        // Mã in trong tệp trùng mã lưu.
        var stored = await db.ReportRecordContents.AsNoTracking().Where(x => x.ReportRecordId == record.Id).Select(x => x.Content).SingleAsync();
        Assert.Equal("CODE-NEW-BC001", System.Text.Encoding.UTF8.GetString(stored));
    }

    [Fact]
    public async Task HigherVersionWrittenWhileRendering_IsDetectedInTransaction_AndNumberKeepsIncreasing()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var (study, run) = await Task026Data.GrrWithRunAsync(db, "GAP");
        var versions = new List<int>();
        var renderer = new DelegateRenderer((_, stamp, _) =>
        {
            versions.Add(stamp.ReportVersion);
            // Tiến trình khác ghi bản số 5 (không đụng số 1 nên chỉ mục duy nhất không bắt được).
            if (versions.Count == 1)
                ExecuteAsync(database, "INSERT INTO ReportRecords (Id, StudyId, AnalysisResultVersion, ReportVersion, GeneratedAtUtc) " +
                    $"VALUES ('{Sql(Guid.NewGuid())}', '{Sql(study)}', 1, 5, '2026-12-14 00:00:00')").GetAwaiter().GetResult();
            return System.Text.Encoding.UTF8.GetBytes(stamp.ReportCode);
        });

        var issued = (await Task026Data.Service(db, renderer).IssueAsync("grr", study, run, "pdf", default))!;
        Assert.Equal([1, 6], versions);
        Assert.Equal((6, "GAP-BC006"), (issued.ReportVersion, issued.ReportCode));
        Assert.Equal([5, 6], await db.ReportRecords.AsNoTracking().Where(x => x.StudyId == study).OrderBy(x => x.ReportVersion).Select(x => x.ReportVersion).ToListAsync());
    }

    // ---------- M131 ----------

    [Fact]
    public async Task RunBecomesHistoricalWhileRendering_IsDetectedInTransaction_AndFileIsRenderedAgainAsHistorical()
    {
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        var (study, run) = await Task026Data.GrrWithRunAsync(db, "HIST");
        var before = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == study);
        var seen = new List<bool>();
        var newToken = Guid.NewGuid();
        var renderer = new DelegateRenderer((source, stamp, _) =>
        {
            seen.Add(source.IsHistorical);
            // Tiến trình khác lưu dữ liệu mới (đổi ConcurrencyToken): run đang xuất thành "Kết quả lịch sử".
            if (seen.Count == 1)
                ExecuteAsync(database, $"UPDATE AnalysisStudies SET ConcurrencyToken = '{Sql(newToken)}' WHERE Id = '{Sql(study)}'").GetAwaiter().GetResult();
            return System.Text.Encoding.UTF8.GetBytes(stamp.ReportCode + (source.IsHistorical ? ":lich-su" : ":hien-hanh"));
        });

        var issued = (await Task026Data.Service(db, renderer).IssueAsync("grr", study, run, "pdf", default))!;
        Assert.Equal([false, true], seen);
        var record = await db.ReportRecords.AsNoTracking().SingleAsync(x => x.Id == issued.Id);
        Assert.True(record.RunWasHistorical);
        Assert.Equal("HIST-BC001:lich-su", System.Text.Encoding.UTF8.GetString(issued.Content));
        // Xuất từ run lịch sử không đặt Reported (R5).
        var after = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == study);
        Assert.Equal((before.Status, newToken), (after.Status, after.ConcurrencyToken));
        Assert.NotEqual(StudyStatus.Reported, after.Status);
    }
}
