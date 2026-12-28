using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.GRR;
using MSA.Analyzer.Core.Models;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.Task026;
using MSA.Analyzer.Tests.Task043;
using MSA.Analyzer.Web.Reporting;
using static MSA.Analyzer.Tests.DevFix086.DevFix086QrTests;

namespace MSA.Analyzer.Tests.DevFix086;

/// <summary>
/// BUG-086, QR-PASS-CRITERIA v1.3 §5.4 (P-G1..P-G5, P-A1, P-A2) và §9.5: payload thiếu một phần là không đọc được; mọi run lành, kể cả các ca dễ nhầm,
/// vẫn đọc được. Trang Kết quả, báo cáo và xuất tệp của các kiểu hỏng được kiểm ở <c>DevFix085PayloadTests</c> (cùng một chỗ đọc).
/// </summary>
public sealed class DevFix086PayloadTests
{
    private const string With = "WITH_INTERACTION", Without = "WITHOUT_INTERACTION";
    private static readonly string[] FullRows = ["Part", "Operator", "Part × Operator", "Repeatability", "Total"];

    private static JsonObject Stat(JsonObject root) => root["Statistics"]!.AsObject();
    private static JsonArray List(JsonObject root, string name) => Stat(root)[name]!.AsArray();
    private static JsonNode Total(JsonObject root) => List(root, "Components").Single(x => (string)x!["Name"]! == "Total GR&R")!;

    /// <summary>Kiểu hỏng → (sửa payload, phần lý do phải nêu). Payload gốc: G-P1 (Passed, WITHOUT_INTERACTION).</summary>
    private static readonly Dictionary<string, (Action<JsonObject> Edit, string Reason)> Broken = new()
    {
        ["P-G2 Full rỗng"] = (r => Stat(r)["Full"] = new JsonArray(), "bảng ANOVA đầy đủ"),
        ["P-G2 Full mất dòng Total"] = (r => List(r, "Full").RemoveAt(4), "bảng ANOVA đầy đủ"),
        ["P-G2 Full sai thứ tự"] = (r => { var x = List(r, "Full")[0]!; List(r, "Full").RemoveAt(0); List(r, "Full").Insert(1, x); }, "bảng ANOVA đầy đủ"),
        ["P-G2 Full lặp dòng"] = (r => List(r, "Full").Add(List(r, "Full")[4]!.DeepClone()), "bảng ANOVA đầy đủ"),
        ["P-G3 mô hình lạ"] = (r => Stat(r)["SelectedModel"] = "bi-mat-86", "mô hình được chọn không hợp lệ"),
        ["P-G4 mô hình null, còn kết quả"] = (r => Stat(r)["SelectedModel"] = null, "không có mô hình"),
        ["P-G5 Final rỗng"] = (r => Stat(r)["Final"] = new JsonArray(), "bảng ANOVA cuối"),
        ["P-G5 Final của mô hình kia"] = (r => Stat(r)["Final"] = List(r, "Full").DeepClone(), "bảng ANOVA cuối"),
        ["P-G5 Components rỗng"] = (r => Stat(r)["Components"] = new JsonArray(), "thành phần phương sai"),
        ["P-G5 mất Total GR&R"] = (r => List(r, "Components").Remove(Total(r)), "thành phần phương sai"),
        ["P-G5 lặp Total GR&R"] = (r => List(r, "Components").Add(Total(r).DeepClone()), "thành phần phương sai"),
        ["P-G5 lặp thay cho dòng khác"] = (r => List(r, "Components")[0] = Total(r).DeepClone(), "thành phần phương sai"),
        ["P-G5 GrrRatio null"] = (r => Stat(r)["GrrRatio"] = null, "thiếu %GRR hoặc ndc"),
        ["P-G5 NdcRaw null"] = (r => Stat(r)["NdcRaw"] = null, "thiếu %GRR hoặc ndc")
    };

    public static TheoryData<string> BrokenKinds => [.. Broken.Keys];

    private static string ReadGrr(string payload, string algorithm = GrrResult.AlgorithmVersion)
    {
        var ok = RunPayload.TryReadGrr(payload, algorithm, out var snapshot, out var reason);
        Assert.Equal(ok, snapshot is not null);
        Assert.Equal(ok, reason.Length == 0);
        return reason;
    }

    private static string ReadArr(string payload, string algorithm = AttributeResult.AlgorithmVersion)
    {
        var ok = RunPayload.TryReadArr(payload, algorithm, out var result, out var reason);
        Assert.Equal(ok, result is not null);
        Assert.Equal(ok, reason.Length == 0);
        return reason;
    }

    /// <summary>Run của phiên bản thuật toán khác không có mẫu để kiểm nên giữ mức kiểm của DEV-FIX-085: không áp điều kiện mới.</summary>
    [Theory]
    [MemberData(nameof(BrokenKinds))]
    public void Grr_IncompletePayload_IsUnreadable_OnlyForCurrentAlgorithm(string kind)
    {
        var (edit, expected) = Broken[kind];
        var payload = Edit(GrrPayload(), edit);
        var reason = ReadGrr(payload);
        Assert.Contains(expected, reason, StringComparison.Ordinal);
        Assert.DoesNotContain("bi-mat", reason, StringComparison.Ordinal);
        Assert.Equal("", ReadGrr(payload, "crossed-random-effects-1.0"));
    }

    /// <summary>P-G1: thiếu khóa ở bất kỳ bảng ANOVA nào là hỏng; khóa có giá trị null (dòng sai số, Total) là lành.</summary>
    [Theory]
    [InlineData("Source")]
    [InlineData("Ss")]
    [InlineData("Df")]
    [InlineData("Ms")]
    [InlineData("F")]
    [InlineData("PValue")]
    [InlineData("ErrorTerm")]
    [InlineData("DenominatorDf")]
    [InlineData("FDiagnostic")]
    public void Grr_AnovaRowWithoutKey_IsUnreadable(string key)
    {
        foreach (var (table, row) in new[] { ("Full", 0), ("Full", 4), ("Final", 1), ("Final", 3) })
        {
            var payload = Edit(GrrPayload(), r => Assert.True(List(r, table)[row]!.AsObject().Remove(key)));
            Assert.StartsWith($"JSON sai cú pháp hoặc thiếu trường tại $.Statistics.{table}[{row}]", ReadGrr(payload), StringComparison.Ordinal);
            // Tem QR dùng cùng cách đọc: không có điều kiện này thì run vẫn là "Đủ điều kiện".
            Assert.Equal((QrEligibilityOutcome.NotEvaluated, QrRuleCodes.Integrity), Evaluate(StudyType.Grr, payload, GrrResult.AlgorithmVersion));
            // Bốn khóa đầu không có giá trị mặc định nên DEV-FIX-085 đã bắt ở mọi phiên bản.
            Assert.Equal(key is "Source" or "Ss" or "Df" or "Ms", ReadGrr(payload, "crossed-random-effects-1.0").Length > 0);
        }
    }

    /// <summary>P-G4: từng trường của run "không chọn được mô hình" phải trống; phân loại phải là Not Evaluated, CLS-NE-MISSING.</summary>
    [Fact]
    public void Grr_NoModel_MustHaveNoResult()
    {
        var healthy = GrrPayload("G-NE2");
        Assert.Equal("", ReadGrr(healthy));
        var filled = JsonNode.Parse(GrrPayload())!.AsObject();
        foreach (var name in new[] { "Final", "Components", "GrrRatio", "NdcRaw", "SelectionReason" })
            Assert.Contains("không có mô hình", ReadGrr(Edit(healthy, r => Stat(r)[name] = Stat(filled)[name]!.DeepClone())), StringComparison.Ordinal);
        foreach (var (name, value) in new (string, JsonNode)[] { ("Status", (int)GrrClassificationStatus.Passed), ("RuleId", "CLS-NE-INVALID"), ("NdcInteger", 7) })
            Assert.Contains("không có mô hình", ReadGrr(Edit(healthy, r => r["Classification"]![name] = value)), StringComparison.Ordinal);
    }

    /// <summary>P-A1, P-A2: mất người đánh giá, hoặc bất kỳ ô nào của ma trận hệ thống khác tổng.</summary>
    [Fact]
    public void Arr_MissingAppraiser_IsUnreadable_OnlyForCurrentAlgorithm()
    {
        var good = ArrPayload("A-F1_miss");
        Assert.Equal("", ReadArr(good));
        var broken = new Dictionary<string, string>
        {
            [Edit(good, r => r["Appraisers"] = new JsonArray())] = "không có người đánh giá",
            [Edit(ArrPayload("A-NE2_only_na"), r => r["Appraisers"] = new JsonArray())] = "không có người đánh giá",
            [Edit(good, r => r["Appraisers"]!.AsArray().RemoveAt(1))] = "tổng của các người đánh giá",
            [Edit(good, r => r["Appraisers"]!.AsArray().Add(r["Appraisers"]![0]!.DeepClone()))] = "tổng của các người đánh giá"
        };
        foreach (var cell in new[] { "TrueAccept", "FalseAccept", "FalseReject", "TrueReject" })
            broken.Add(Edit(good, r => r["Confusion"]![cell] = (int)r["Confusion"]![cell]! + 1), "tổng của các người đánh giá");
        // Tổng vượt phạm vi int: vẫn chỉ báo không đọc được, không ném lỗi.
        broken.Add(Edit(good, r => { foreach (var x in r["Appraisers"]!.AsArray()) x!["Confusion"]!["TrueAccept"] = int.MaxValue; }), "tổng của các người đánh giá");
        foreach (var (payload, expected) in broken)
        {
            Assert.Contains(expected, ReadArr(payload), StringComparison.Ordinal);
            Assert.Equal("", ReadArr(payload, "attribute-agreement-1.0"));
        }
    }

    /// <summary>Mọi bộ dữ liệu chuẩn (QR-PASS-CRITERIA §9) đọc được và ghi lại trùng từng byte.</summary>
    [Fact]
    public void Fixtures_AreReadable()
    {
        foreach (var item in QrFixtures.GrrCases)
        {
            var payload = GrrPayload(item.Name);
            Assert.True(RunPayload.TryReadGrr(payload, GrrResult.AlgorithmVersion, out var snapshot, out var reason), item.Name + ": " + reason);
            Assert.Equal(payload, JsonSerializer.Serialize(snapshot));
        }
        var files = QrFixtures.ArrFiles();
        Assert.Equal(12, files.Count);
        foreach (var file in files)
        {
            var payload = ArrPayload(file);
            Assert.True(RunPayload.TryReadArr(payload, AttributeResult.AlgorithmVersion, out var result, out var reason), file + ": " + reason);
            Assert.Equal(payload, JsonSerializer.Serialize(result));
        }
    }

    /// <summary>
    /// H-1..H-4 qua đúng luồng của ứng dụng (phiếu đo → phân tích → đọc run → báo cáo), có và không có LSL/USL. Ghim cả các giá trị null và 0 làm ca này
    /// dễ bị coi nhầm là hỏng.
    /// </summary>
    [Theory]
    [InlineData("H-1", Without, "CLS-NE-INVALID", 7, 4)]
    [InlineData("H-2", With, "CLS-NDC-LT5", 7, 5)]
    [InlineData("H-3", Without, "CLS-NDC-LT5", 7, 4)]
    [InlineData("H-4 mọi số đo bằng nhau", null, "CLS-NE-MISSING", 0, 0)]
    [InlineData("H-4 lần đo lặp giống hệt", null, "CLS-NE-MISSING", 0, 0)]
    public async Task Healthy_Grr_EdgeRuns_StayReadable(string name, string? model, string rule, int components, int finalRows)
    {
        Func<int, int, int, decimal> value = name switch
        {
            "H-1" => (i, j, t) => (i, j, t) == (0, 0, 1) ? 0.1m : i * 10_000_000_000m,
            "H-2" => (i, j, _) => i == j ? 1 : 0,
            "H-3" => (_, _, t) => t,
            "H-4 mọi số đo bằng nhau" => (_, _, _) => 5,
            _ => (i, j, _) => 2 * i + j
        };
        await using var database = await Task026Database.CreateAsync();
        await using var db = database.Context();
        foreach (var limits in new[] { false, true })
        {
            var study = await new StudyService(db).CreateAsync(new StudySaveRequest
            {
                Code = $"H86-{limits}", Type = StudyType.Grr, ModelCode = "M86", ProcessCode = "OP-86", ProcessName = "Ca lành dễ nhầm", NumberOfParts = 3,
                NumberOfAppraisers = 2, NumberOfTrials = 2, MeasurementUnit = "mm", AnalysisMethod = "Balanced Crossed ANOVA",
                LowerSpecificationLimit = limits ? 0 : null, UpperSpecificationLimit = limits ? 100 : null
            });
            var service = new GrrWorksheetService(db);
            var (loaded, rows) = await service.LoadAsync(study);
            await service.SaveAsync(study, loaded.ConcurrencyToken, rows.Select((r, n) => r with { Measurement = value(n / 4, n / 2 % 2, n % 2) }).ToList());
            db.ChangeTracker.Clear();
            var ready = await service.GetReadinessAsync(study);
            var run = await service.AnalyzeAsync(study, ready.ConcurrencyToken, ready.DatasetVersion, default);
            db.ChangeTracker.Clear();

            var view = (await service.GetAnalysisAsync(study, run, default))!; // không ném RunPayloadException
            var (s, c) = (view.Snapshot.Statistics, view.Snapshot.Classification);
            Assert.Equal((model, rule, components, finalRows), (s.SelectedModel, c.RuleId, s.Components.Count, s.Final.Count));
            Assert.Equal(FullRows, s.Full.Select(x => x.Source));
            Assert.Equal((null, null, null), (s.Full[4].Ms, s.Full[4].F, s.Full[4].PValue));
            Assert.All(s.Components, x => Assert.Equal(limits && x.IsIncluded, x.ToleranceRatio is not null));
            switch (name)
            {
                case "H-1":
                    Assert.Equal((GrrClassificationStatus.NotEvaluated, (int?)null), (c.Status, c.NdcInteger));
                    Assert.Equal(2.88674e-12, s.GrrRatio!.Value, 1e-16);
                    Assert.Equal(4.88440e11, s.NdcRaw!.Value, 1e7);
                    break;
                case "H-2":
                    Assert.Equal((null, 0d, "ABOVE_FINITE_RANGE"), (s.Full[2].F, s.Full[2].PValue, s.Full[2].FDiagnostic));
                    Assert.Equal((1d, 0d), (s.GrrRatio, s.NdcRaw));
                    break;
                case "H-3":
                    Assert.All(s.Full.Take(2), x => Assert.Equal((null, null, "UNDEFINED"), (x.F, x.PValue, x.FDiagnostic)));
                    Assert.Equal((1d, 0d), (s.GrrRatio, s.NdcRaw));
                    break;
            }
            var payload = (await db.GrrAnalysisRuns.AsNoTracking().SingleAsync(x => x.Id == run)).Payload;
            Assert.Equal(payload, JsonSerializer.Serialize(view.Snapshot));
            // Tem QR: từ chối vì phân loại, không phải vì dữ liệu không toàn vẹn.
            var (_, codes) = Evaluate(StudyType.Grr, payload, GrrResult.AlgorithmVersion);
            Assert.Equal((c.IsEvaluated ? QrRuleCodes.GrrFailed : QrRuleCodes.GrrNotEvaluated) + "," + rule, codes);
            var source = (await Task026Data.Service(db).GetSourceAsync("grr", study, run, default))!;
            Assert.NotNull(AnalysisReport.From(source, null));
        }
    }

    /// <summary>H-5 và các Study AR&amp;R nhỏ hoặc không có mẫu chuẩn: một người, một lần, kappa và khoảng tin cậy null.</summary>
    [Fact]
    public void Healthy_Arr_SmallOrWithoutStandard_StayReadable()
    {
        var single = QrFixtures.BuildArr("A-NE2_only_na").Statistics;
        Assert.Single(single.Appraisers);
        Assert.Equal((1, 0, null, null), (single.Trials, single.PartsWithStandard, single.FleissKappa, single.FleissConfidence95));
        Assert.Equal("", ReadArr(JsonSerializer.Serialize(single)));
        foreach (var (parts, appraisers, trials) in new[] { (1, 1, 1), (2, 1, 1), (2, 1, 3), (3, 2, 1), (4, 3, 2) })
        foreach (var standard in new Func<int, bool?>[] { _ => null, p => p % 2 == 0, p => p == 1 ? null : true })
        {
            var input = from p in Enumerable.Range(1, parts) from a in Enumerable.Range(1, appraisers) from t in Enumerable.Range(1, trials)
                select new AttributeAssessment($"{p}", $"{a}", t, (p + a * t) % 3 != 0, standard(p));
            Assert.Equal("", ReadArr(JsonSerializer.Serialize(new AttributeAgreementCalculator().Calculate(input.ToList()))));
        }
    }
}
