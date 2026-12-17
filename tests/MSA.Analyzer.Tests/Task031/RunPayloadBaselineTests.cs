using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Tests.Task031;

/// <summary>
/// TASK-031 (ADR-003 §9 mục 5): run là snapshot bất biến; payload tạo sau khi đổi sang phân tích ba pha phải trùng byte với payload
/// do mã trước khi sửa (<c>accept/TASK-027</c> + CLAUDE.md, commit <c>90b7636</c>) tạo cho cùng bộ dữ liệu chuẩn.
/// SHA-256 kỳ vọng lấy bằng chương trình sinh payload chạy trên checkout sạch của commit đó
/// (bằng chứng: <c>Report_progress\TASK-031\Test_Evidence\payload\</c>).
/// </summary>
public sealed class RunPayloadBaselineTests
{
    [Fact]
    public async Task StandardDatasets_ProducePayloadsByteIdenticalToBaseline()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new AnalyzerDbContext(new DbContextOptionsBuilder<AnalyzerDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        var studies = new StudyService(db);
        var actual = new Dictionary<string, string>();

        async Task Grr(string name, int p, int o, int t, decimal? lsl, decimal? usl, Func<int, int, int, decimal> value)
        {
            var id = await studies.CreateAsync(new StudySaveRequest { Type = StudyType.Grr, ModelCode = "PAY", ProcessCode = name,
                ProcessName = name, NumberOfParts = p, NumberOfAppraisers = o, NumberOfTrials = t, MeasurementUnit = "mm",
                AnalysisMethod = "Balanced Crossed ANOVA", LowerSpecificationLimit = lsl, UpperSpecificationLimit = usl });
            var service = new GrrWorksheetService(db);
            var (study, rows) = await service.LoadAsync(id);
            rows = rows.Select(r => r with { Measurement = value(int.Parse(r.PartId[1..], CultureInfo.InvariantCulture),
                int.Parse(r.OperatorId[2..], CultureInfo.InvariantCulture), r.Trial) }).ToList();
            await service.SaveAsync(id, study.ConcurrencyToken, rows);
            var ready = await service.GetReadinessAsync(id);
            var runId = await service.AnalyzeAsync(id, ready.ConcurrencyToken, ready.DatasetVersion, default);
            var run = await db.GrrAnalysisRuns.AsNoTracking().SingleAsync(x => x.Id == runId);
            actual[name] = $"{run.AlgorithmVersion} {Sha(run.Payload)}";
        }

        async Task Arr(string name, int p, int o, int t, Func<int, bool> reference, Func<int, int, int, bool> decision)
        {
            var id = await studies.CreateAsync(new StudySaveRequest { Type = StudyType.Arr, ModelCode = "PAY", ProcessCode = name,
                ProcessName = name, NumberOfParts = p, NumberOfAppraisers = o, NumberOfTrials = t,
                AnalysisMethod = AnalysisMethodCatalog.AttributeAgreement });
            var worksheet = new ArrWorksheetService(db);
            for (var page = 1; ; page++)
            {
                var sheet = await worksheet.LoadAsync(id, page, default);
                var fields = new Dictionary<string, string[]>();
                for (var part = sheet.FirstPart; part <= sheet.LastPart; part++)
                {
                    fields[$"reference.{part}"] = [reference(part) ? "OK" : "NG"];
                    foreach (var cell in sheet.Cells(part))
                        fields[cell.FormKey] = [decision(cell.PartId, cell.AppraiserId, cell.Trial) ? "OK" : "NG"];
                }
                await worksheet.SaveAsync(id, page, sheet.Study.ConcurrencyToken, fields, default);
                if (page == sheet.PageCount) break;
            }
            var current = (await worksheet.LoadAsync(id, 1, default)).Study;
            var runId = await new ArrAnalysisService(db, worksheet, new AttributeAgreementCalculator())
                .AnalyzeAsync(id, current.ConcurrencyToken, current.DatasetVersion, default);
            var run = await db.ArrAnalysisRuns.AsNoTracking().SingleAsync(x => x.Id == runId);
            actual[name] = $"{run.AlgorithmVersion} {Sha(run.Payload)}";
        }

        var height = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Heightgau.csv")).Skip(1)
            .Select(l => l.Split(',').Select(f => f.Trim('"')).ToArray())
            .ToDictionary(x => (int.Parse(x[0], CultureInfo.InvariantCulture), int.Parse(x[1][2..], CultureInfo.InvariantCulture),
                int.Parse(x[2], CultureInfo.InvariantCulture)), x => decimal.Parse(x[3], CultureInfo.InvariantCulture));
        await Grr("GRR-HEIGHTGAU", 10, 3, 3, null, null, (p, o, t) => height[(p, o, t)]);
        await Grr("GRR-HEIGHTGAU-SPEC", 10, 3, 3, 0.32m, 0.42m, (p, o, t) => height[(p, o, t)]);
        decimal[] bench = [6.25m, 8.25m, 7.75m, 9.75m, 9.75m, 11.75m, 12.25m, 14.25m];
        await Grr("GRR-BENCH-2x2x2", 2, 2, 2, 0m, 16m, (p, o, t) => bench[(p - 1) * 4 + (o - 1) * 2 + (t - 1)]);
        await Grr("GRR-10000", 100, 10, 10, 9m, 11m, (p, o, t) => 10m + ((p * 7919 + o * 104729 + t * 31) % 1000) / 10000m + p / 1000m);
        await Arr("ARR-FIXTURE-20x3x2", 20, 3, 2, p => p <= 10, (p, r, t) => r == 3 && t == 2 ? !(p <= 10) : p <= 10);
        await Arr("ARR-50x3x3", 50, 3, 3, p => p % 3 != 0, (p, r, t) => ((p * 31 + r * 17 + t * 7) % 11) < 8 ? p % 3 != 0 : p % 3 == 0);

        var expected = new Dictionary<string, string>
        {
            ["GRR-HEIGHTGAU"] = "crossed-random-effects-1.1 A800108E57BAB3D0A4BBA9668A9C787EE88B1676A1A84CBDED2F69C209891953",
            ["GRR-HEIGHTGAU-SPEC"] = "crossed-random-effects-1.1 801CD0C4B4DDC807E03CF0E2B4D3C3465B397C0D3C324E5A052E5A8FA5B2280C",
            ["GRR-BENCH-2x2x2"] = "crossed-random-effects-1.1 42244ACF2FFE40E8CCA1CA6ACD391AB11460DF58772ED95BFC3A8A0C562824F7",
            ["GRR-10000"] = "crossed-random-effects-1.1 C907882D9DD4E19EC5E960DC75996F86B5EFE652162D9DA6E58593F943FC696B",
            ["ARR-FIXTURE-20x3x2"] = "attribute-agreement-1.1 5F6F60F8DEE05342BBE2A0204EED48E6FF9C1D24E28837B9BC4A79B7862B9AE9",
            ["ARR-50x3x3"] = "attribute-agreement-1.1 E535F8651C614F542D0A7859CB8144E57F713D52569494CDD5965E3CEF2CE661",
        };
        Assert.Equal(expected, actual);
    }

    private static string Sha(string payload) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
}
