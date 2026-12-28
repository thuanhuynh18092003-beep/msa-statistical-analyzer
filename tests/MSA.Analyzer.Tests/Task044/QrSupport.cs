using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MSA.Analyzer.Core.Auditing;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Auditing;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Migrations;
using MSA.Analyzer.Infrastructure.Qr;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.DevFix031a;
using MSA.Analyzer.Tests.DevFix053;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task031;
using MSA.Analyzer.Tests.Task034;
using MSA.Analyzer.Tests.Task035;
using MSA.Analyzer.Tests.Task043;

namespace MSA.Analyzer.Tests.Task044;

/// <summary>TASK-044: dữ liệu và dịch vụ dùng chung cho test tem QR (CSDL SQLite tạm, cổng ghi bật, bộ canh lệnh ghi ở chế độ ném lỗi).</summary>
internal static class QrSupport
{
    public const string Engineer = "u-engineer";
    public const string Engineer2 = "u-engineer-2";
    public const string Approver = "u-approver";
    public const string Approver2 = "u-approver-2";
    public const string BaseUrl = "https://msa.nhamay.local";

    public static readonly QrOptions Options = new() { Enabled = true, PublicBaseUrl = BaseUrl };

    /// <summary>Giờ Việt Nam cố định (UTC+7), không phụ thuộc cơ sở dữ liệu múi giờ của máy chạy test.</summary>
    public static readonly TimeZoneInfo Vietnam = TimeZoneInfo.CreateCustomTimeZone("UTC+07-test", TimeSpan.FromHours(7), "UTC+07", "UTC+07");

    public static readonly DateTimeOffset Now = new(2026, 12, 27, 2, 0, 0, TimeSpan.Zero);

    /// <summary>Đồng hồ cố định có múi giờ địa phương chọn được.</summary>
    public sealed class Clock(DateTimeOffset now, TimeZoneInfo? zone = null) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone { get; } = zone ?? Vietnam;
    }

    public static QrEligibilityService Eligibility(bool allowConditional = false, bool requireExecutor = true) =>
        new(QrCriteriaOptions.Default with
        {
            Grr = QrCriteriaOptions.Default.Grr with { AllowConditional = allowConditional },
            RequireExecutor = requireExecutor
        });

    /// <summary>AuditLog ghi thật (sự kiện Access.Denied của bốn mắt) vào cùng CSDL, qua DbContext riêng của scope.</summary>
    public static AuditLog SecurityLog(Func<AnalyzerDbContext> context, AuditTrail trail)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => context());
        return new AuditLog(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), trail,
            new AuditFailureThrottle(TimeProvider.System), NullLogger<AuditLog>.Instance);
    }

    public static QrApprovalService Service(GateDb database, AnalyzerDbContext db, string user, QrEligibilityService? eligibility = null,
        TimeProvider? clock = null, LabelCodeGenerator? codes = null, QrOptions? options = null,
        Microsoft.Extensions.Logging.ILogger<QrApprovalService>? logger = null)
    {
        var time = clock ?? new Clock(Now);
        var trail = TestAudit.Trail(new TestCurrentUser(user, user), time);
        return new QrApprovalService(db, eligibility ?? Eligibility(), options ?? Options, trail,
            SecurityLog(() => database.Context(), trail), codes, time, logger);
    }

    /// <summary>Run GR&amp;R đơn vị (TASK-043) thành payload <see cref="GrrAnalysisSnapshot"/> như bộ tính lưu.</summary>
    public static string Payload(QrGrrRunInput unit) => JsonSerializer.Serialize(new GrrAnalysisSnapshot(
        "ANOVA", unit.Parts, unit.Operators, unit.Trials, unit.Parts * unit.Operators * unit.Trials, unit.Lsl, unit.Usl, "mm",
        unit.SpecificationVersion!, Complete(unit.Statistics!), unit.Classification!));

    /// <summary>
    /// DEV-FIX-086: run đơn vị chỉ có hai thành phần và không có bảng ANOVA. Payload lưu trong CSDL phải đầy đủ (QR-PASS-CRITERIA v1.3 §5.4) nên phần
    /// còn thiếu được thêm vào; %GRR, ndc và các thành phần có sẵn giữ nguyên.
    /// </summary>
    private static GrrResult Complete(GrrResult unit)
    {
        static AnovaRow[] Rows(params string[] sources) => [.. sources.Select(x => new AnovaRow(x, 1, 1, x == "Total" ? null : 1))];
        var full = Rows("Part", "Operator", "Part × Operator", "Repeatability", "Total");
        if (unit.GrrRatio is null || unit.NdcRaw is null) return new GrrResult { Full = full };
        string[] names = ["Repeatability", "Operator", "Part × Operator", "Reproducibility", "Total GR&R", "Part-to-Part", "Total Variation"];
        return unit with
        {
            Full = full, Final = Rows("Part", "Operator", "Pooled Error", "Total"),
            Components = [.. names.Select(x => unit.Components.SingleOrDefault(c => c.Name == x) ??
                new VarianceComponent(x, null, 0, false, true, 0, 0, null, null, null))]
        };
    }

    /// <summary>Đạt: %GRR 5 %, ndc 20, 10 × 3 × 3, không LSL/USL.</summary>
    public static QrGrrRunInput Eligible => QrEligibilityUnitTests.Grr(0.05, 20);

    /// <summary>
    /// Tạo Study GR&amp;R (StudyService) và chèn trực tiếp một run hiện hành (token phân tích hiệu lực của Study) với payload đã cho — cùng
    /// đường INSERT của bộ tính (qua cổng ghi). <paramref name="snapshotToken"/> khác token hiệu lực → run lịch sử.
    /// </summary>
    public static Task<(Guid StudyId, Guid RunId)> SeedGrrAsync(GateDb database, string code, QrGrrRunInput? unit = null,
        string? executedBy = Engineer, DateTime? executedAtUtc = null, string? algorithmVersion = null, Guid? snapshotToken = null) =>
        SeedGrrAsync(() => database.Context(), code, unit, executedBy, executedAtUtc, algorithmVersion, snapshotToken);

    public static async Task<(Guid StudyId, Guid RunId)> SeedGrrAsync(Func<AnalyzerDbContext> context, string code, QrGrrRunInput? unit = null,
        string? executedBy = Engineer, DateTime? executedAtUtc = null, string? algorithmVersion = null, Guid? snapshotToken = null)
    {
        Guid studyId;
        await using (var db = context()) studyId = await new StudyService(db).CreateAsync(Task031Db.GrrRequest(code));
        var runId = await AddRunAsync(context, studyId, unit ?? Eligible, executedBy, executedAtUtc, algorithmVersion, snapshotToken);
        return (studyId, runId);
    }

    public static async Task<Guid> AddRunAsync(Func<AnalyzerDbContext> context, Guid studyId, QrGrrRunInput unit, string? executedBy = Engineer,
        DateTime? executedAtUtc = null, string? algorithmVersion = null, Guid? snapshotToken = null)
    {
        await using var db = context();
        await using var transaction = await db.BeginWriteTransactionAsync();
        var study = await db.AnalysisStudies.AsNoTracking().SingleAsync(x => x.Id == studyId);
        var run = new GrrAnalysisRun
        {
            Id = Guid.NewGuid(), StudyId = studyId, DatasetVersion = study.DatasetVersion,
            SnapshotToken = snapshotToken ?? StudyTokens.Effective(study), AlgorithmVersion = algorithmVersion ?? unit.AlgorithmVersion,
            ExecutedAtUtc = executedAtUtc ?? new DateTime(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc), Payload = Payload(unit), ExecutedByUserId = executedBy
        };
        db.GrrAnalysisRuns.Add(run);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return run.Id;
    }

    /// <summary>Số dòng của năm bảng tem QR và số sự kiện kiểm toán theo kết quả.</summary>
    public sealed record Counts(long Decisions, long Events, long Labels, long Revocations, long Renders, long AuditSuccess, long AuditDenied)
    {
        public long Business => Decisions + Events + Labels + Revocations + Renders;
    }

    public static async Task<Counts> CountsAsync(GateDb database)
    {
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        async Task<long> C(string sql) => await Task026Data.ScalarAsync(connection, sql);
        return new Counts(await C("SELECT COUNT(*) FROM QrEligibilityDecisions"), await C("SELECT COUNT(*) FROM QrApprovalEvents"),
            await C("SELECT COUNT(*) FROM Labels"), await C("SELECT COUNT(*) FROM LabelRevocations"), await C("SELECT COUNT(*) FROM LabelRenderEvents"),
            await C($"SELECT COUNT(*) FROM AuditEvents WHERE Outcome = '{AuditOutcomes.Success}'"),
            await C($"SELECT COUNT(*) FROM AuditEvents WHERE Action = '{AuditActions.AccessDenied}'"));
    }

    /// <summary>Ảnh chụp từng byte (kể cả rowid, kiểu lưu) của Study và hai bảng run (AC-QR-11).</summary>
    public static async Task<string> StudyAndRunsAsync(GateDb database)
    {
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var parts = new List<string>();
        foreach (var table in new[] { "AnalysisStudies", "StudyConfigurations", "GrrAnalysisRuns", "ArrAnalysisRuns", "GrrObservations" })
            parts.Add(table + "\n" + string.Join("\n", await ReportGuard.DumpWithRowidAsync(connection, table)));
        return string.Join("\n#\n", parts);
    }

    /// <summary>Mọi bảng (trừ bảng hệ thống), kể cả rowid và kiểu lưu.</summary>
    public static async Task<Dictionary<string, List<string>>> AllTablesAsync(SqliteConnection connection)
    {
        var tables = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsLock' ORDER BY name";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        }
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in tables) result[table] = await ReportGuard.DumpWithRowidAsync(connection, table);
        return result;
    }

    public static void AssertSameTables(Dictionary<string, List<string>> before, Dictionary<string, List<string>> after, string because)
    {
        Assert.Equal(before.Keys, after.Keys);
        foreach (var (table, rows) in before)
            Assert.True(rows.SequenceEqual(after[table]), $"{because}: bảng {table} đã bị đổi");
    }

    /// <summary>Đề nghị (Kỹ sư 2) rồi phê duyệt (Người phê duyệt) một run đạt; trả kết quả phê duyệt.</summary>
    public static async Task<QrActionResult> RequestAndApproveAsync(GateDb database, Guid studyId, Guid runId, string requester = Engineer2,
        string approver = Approver, QrEligibilityService? eligibility = null, TimeProvider? clock = null, LabelCodeGenerator? codes = null,
        string? conditionalReason = null)
    {
        await using (var db = database.Context())
        {
            var request = await Service(database, db, requester, eligibility, clock).RequestAsync(studyId, runId, await SequenceAsync(database, runId), default);
            Assert.True(request.Succeeded, request.Message + " " + string.Join(",", request.RuleCodes));
        }
        await using var approveDb = database.Context();
        return await Service(database, approveDb, approver, eligibility, clock, codes)
            .ApproveAsync(studyId, runId, await SequenceAsync(database, runId), conditionalReason, default);
    }

    public static async Task<int> SequenceAsync(GateDb database, Guid runId)
    {
        await using var db = database.Context();
        return await db.QrApprovalEvents.Where(x => x.GrrRunId == runId || x.ArrRunId == runId).MaxAsync(x => (int?)x.Sequence) ?? 0;
    }

    /// <summary>Mã sự kiện kiểm toán có tiền tố đã cho, theo thứ tự ghi (rowid; đồng hồ cố định nên thời điểm trùng nhau).</summary>
    public static async Task<List<string>> AuditActionsAsync(GateDb database, string prefix)
    {
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Action FROM AuditEvents WHERE substr(Action, 1, length($p)) = $p ORDER BY rowid";
        command.Parameters.AddWithValue("$p", prefix);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<string>();
        while (await reader.ReadAsync()) result.Add(reader.GetString(0));
        return result;
    }

    public static string[] NewTableNames => QrLabelTriggers.Tables;
}
