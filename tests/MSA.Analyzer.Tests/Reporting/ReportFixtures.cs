using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Models;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Entities;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Web.Reporting;
using PdfSharp.Fonts;

namespace MSA.Analyzer.Tests.Reporting;

internal static class ReportFixtures
{
    private static readonly object FontGate = new();

    /// <summary>Đăng ký phông giống Program.cs. Không có phông thì báo lỗi rõ ràng (không bỏ qua test).</summary>
    public static void EnsurePdfFont()
    {
        lock (FontGate)
        {
            if (GlobalFontSettings.FontResolver is not null) return;
            var path = ReportFontResolver.FindFont(Environment.GetEnvironmentVariable("MSA_REPORT_FONT"))
                ?? throw new InvalidOperationException("Máy kiểm thử không có phông TrueType (arial.ttf hoặc DejaVuSans.ttf) để xuất PDF.");
            GlobalFontSettings.FontResolver = new ReportFontResolver(path);
            MigraDoc.PredefinedFontsAndChars.ErrorFontName = "MSA Report";
        }
    }

    /// <summary>
    /// GR&amp;R 2 mẫu × 2 người × 2 lần qua luồng thật (SQLite in-memory, lưu, phân tích, đọc lại snapshot).
    /// Bộ số liệu là benchmark đã dùng trong GrrWorksheetTests: mô hình WITHOUT_INTERACTION, MS gộp 1,7.
    /// </summary>
    public static async Task<(Guid StudyId, GrrAnalysisView View)> GrrBenchmarkAsync(bool withLimits, bool historical = false)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        var request = new StudySaveRequest
        {
            Code = "REPORT-GRR", Name = "Báo cáo GR&R", ModelCode = "MODEL-A01", ProcessCode = "OP-010",
            ProcessName = "Kiểm tra kích thước", Type = StudyType.Grr, NumberOfParts = 2, NumberOfAppraisers = 2,
            NumberOfTrials = 2, MeasurementUnit = "mm", AnalysisMethod = AnalysisMethodCatalog.BalancedCrossedAnova,
            LowerSpecificationLimit = withLimits ? 0 : null, UpperSpecificationLimit = withLimits ? 16 : null
        };
        var id = await new StudyService(db).CreateAsync(request);
        var service = new GrrWorksheetService(db);
        var (study, rows) = await service.LoadAsync(id);
        decimal[] values = [6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];
        rows = rows.Select((row, i) => row with { Measurement = values[i] }).ToList();
        await service.SaveAsync(id, study.ConcurrencyToken, rows);
        var ready = await service.GetReadinessAsync(id);
        var run = await service.AnalyzeAsync(id, ready.ConcurrencyToken, ready.DatasetVersion, default);
        if (historical)
        {
            rows[0] = rows[0] with { Measurement = 6.5m };
            await service.SaveAsync(id, ready.ConcurrencyToken, rows);
        }
        return (id, (await service.GetAnalysisAsync(id, run, default))!);
    }

    /// <summary>AR&amp;R 2 mẫu × 2 người × 1 lần qua luồng thật (dữ liệu như ArrAnalysisTests).</summary>
    public static async Task<(Guid StudyId, ArrAnalysisView View)> ArrSmallAsync()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        var id = await new StudyService(db).CreateAsync(new StudySaveRequest
        {
            Type = StudyType.Arr, ModelCode = "ARR", ProcessCode = "QC", ProcessName = "Báo cáo",
            AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement, NumberOfParts = 2,
            NumberOfAppraisers = 2, NumberOfTrials = 1
        });
        var worksheet = new ArrWorksheetService(db);
        var analysis = new ArrAnalysisService(db, worksheet, new AttributeAgreementCalculator());
        var initial = (await worksheet.LoadAsync(id, 1, default)).Study;
        await worksheet.SaveAsync(id, 1, initial.ConcurrencyToken, new Dictionary<string, string[]>
        {
            ["reference.1"] = ["OK"], ["reference.2"] = ["NG"],
            ["assessment.1.1.1"] = ["OK"], ["assessment.1.2.1"] = ["NG"],
            ["assessment.2.1.1"] = ["NG"], ["assessment.2.2.1"] = ["NG"]
        }, default);
        var current = (await worksheet.LoadAsync(id, 1, default)).Study;
        var run = await analysis.AnalyzeAsync(id, current.ConcurrencyToken, current.DatasetVersion, default);
        return (id, (await analysis.GetAsync(id, run, default))!);
    }

    /// <summary>
    /// AR&amp;R lớn tổng hợp, tất định: <paramref name="appraisers"/> người × <paramref name="parts"/> mẫu × <paramref name="trials"/> lần.
    /// Chuẩn: mẫu chia hết cho 3 là NG, còn lại OK. Quyết định bị đảo khi (7p + 3a + 5t) mod 11 = 0.
    /// Tính bằng AttributeAgreementCalculator thật; run chỉ dựng trong bộ nhớ, không ghi CSDL.
    /// </summary>
    public static (Guid StudyId, ArrAnalysisView View) ArrLarge(int appraisers = 100, int parts = 30, int trials = 3)
    {
        var input = new List<AttributeAssessment>(appraisers * parts * trials);
        for (var p = 1; p <= parts; p++)
        {
            var standard = p % 3 != 0;
            for (var a = 1; a <= appraisers; a++)
            for (var t = 1; t <= trials; t++)
            {
                var flip = (p * 7 + a * 3 + t * 5) % 11 == 0;
                input.Add(new AttributeAssessment(p.ToString(CultureInfo.InvariantCulture), a.ToString(CultureInfo.InvariantCulture),
                    t, flip ? !standard : standard, standard));
            }
        }
        var result = new AttributeAgreementCalculator().Calculate(input);
        var studyId = Guid.Parse("00000000-0000-0000-0000-0000000000aa");
        var run = new ArrAnalysisRun
        {
            Id = Guid.Parse("00000000-0000-0000-0000-000000000100"), StudyId = studyId, SnapshotToken = Guid.Empty,
            DatasetVersion = 1, ExecutedAtUtc = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc),
            AlgorithmVersion = AttributeResult.AlgorithmVersion, Payload = JsonSerializer.Serialize(result)
        };
        return (studyId, new ArrAnalysisView(run, false, result));
    }
}
