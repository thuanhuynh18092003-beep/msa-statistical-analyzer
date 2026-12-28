using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MSA.Analyzer.Core.ARR;
using MSA.Analyzer.Core.GRR;

namespace MSA.Analyzer.Infrastructure.Services;

/// <summary>Thông tin của run nằm ở cột riêng (không phụ thuộc payload), đủ để nêu run nào hỏng.</summary>
public sealed record RunHeader(string Kind, Guid StudyId, Guid RunId, int DatasetVersion, DateTime ExecutedAtUtc, string AlgorithmVersion,
    string? ExecutedByUserId);

/// <summary>
/// DEV-FIX-085: payload đã lưu của run không đọc được (CSDL bị sửa hoặc hỏng ngoài ứng dụng). Trang Kết quả và báo cáo bắt <b>đúng</b> ngoại lệ này để
/// hiện thông báo thay cho 500; ngoại lệ khác vẫn đi theo đường cũ.
/// </summary>
public sealed class RunPayloadException(RunHeader run, string reason)
    : Exception($"Dữ liệu kết quả của lần phân tích {run.Kind} {run.RunId} không đọc được: {reason}.")
{
    public RunHeader Run { get; } = run;
    /// <summary>Vị trí hoặc phần bị thiếu, không chứa giá trị trong payload.</summary>
    public string Reason { get; } = reason;
}

/// <summary>
/// DEV-FIX-085: chỗ duy nhất đọc lại payload của run. Payload do ứng dụng ghi luôn có đủ mọi trường (kể cả trường null), nên thiếu trường, null ở chỗ
/// không được null, phần tử null trong danh sách, trạng thái phân loại lạ hoặc số không hữu hạn đều là hỏng: báo không đọc được, không thay bằng giá trị
/// mặc định (0, danh sách rỗng). Không sửa giá trị và không kiểm số liệu có đúng hay không.
/// <para>DEV-FIX-086 (BUG-086, QR-PASS-CRITERIA v1.3 §5.4): thêm điều kiện "payload đầy đủ" P-G1..P-G5, P-A1, P-A2. Chúng suy từ bộ tính hiện hành nên
/// chỉ áp cho run của đúng phiên bản thuật toán đó; run của phiên bản khác giữ mức kiểm của DEV-FIX-085.</para>
/// </summary>
internal static class RunPayload
{
    /// <summary><see cref="GrrResult"/> không có hàm dựng nên <c>RespectRequiredConstructorParameters</c> không bắt được trường thiếu.</summary>
    private static readonly JsonSerializerOptions Strict = Options(typeof(GrrResult));

    /// <summary>P-G1: năm trường của <see cref="AnovaRow"/> có giá trị mặc định nên tùy chọn chung cũng không bắt được; khóa có giá trị null vẫn hợp lệ.</summary>
    private static readonly JsonSerializerOptions StrictCurrentGrr = Options(typeof(GrrResult), typeof(AnovaRow));

    private static JsonSerializerOptions Options(params Type[] allRequired) => new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                type =>
                {
                    if (!allRequired.Contains(type.Type)) return;
                    foreach (var property in type.Properties)
                        if (property.Set is not null) property.IsRequired = true;
                }
            }
        }
    };

    // Viết thẳng theo §5.4, không lấy từ bộ tính: đây là nội dung đã lưu trong CSDL.
    private static readonly string[] FullRows = ["Part", "Operator", "Part × Operator", "Repeatability", "Total"];
    private static readonly string[] PooledRows = ["Part", "Operator", "Pooled Error", "Total"];
    private static readonly string[] ComponentNames =
        ["Repeatability", "Operator", "Part × Operator", "Reproducibility", "Total GR&R", "Part-to-Part", "Total Variation"];

    public static GrrAnalysisSnapshot ReadGrr(string payload, RunHeader run) =>
        TryReadGrr(payload, run.AlgorithmVersion, out var snapshot, out var reason) ? snapshot : throw new RunPayloadException(run, reason);

    public static AttributeResult ReadArr(string payload, RunHeader run) =>
        TryReadArr(payload, run.AlgorithmVersion, out var result, out var reason) ? result : throw new RunPayloadException(run, reason);

    /// <param name="payload">Cột <c>Payload</c> của run.</param>
    /// <param name="algorithmVersion">Cột <c>AlgorithmVersion</c> của run: quyết định có áp điều kiện "payload đầy đủ" hay không.</param>
    /// <param name="snapshot">Kết quả đã lưu; null khi không đọc được.</param>
    /// <param name="reason">Vị trí hoặc phần bị hỏng, không chứa giá trị trong payload.</param>
    public static bool TryReadGrr(string payload, string algorithmVersion, [NotNullWhen(true)] out GrrAnalysisSnapshot? snapshot, out string reason)
    {
        return algorithmVersion == GrrResult.AlgorithmVersion
            ? TryRead(payload, StrictCurrentGrr, x => Defect(x) ?? Incomplete(x), out snapshot, out reason)
            : TryRead(payload, Strict, Defect, out snapshot, out reason);

        static string? Defect(GrrAnalysisSnapshot snapshot) => snapshot.Statistics is var statistics && statistics.Full.Concat(statistics.Final).Any(x => x is null) ? "bảng ANOVA có dòng null"
            : statistics.Components.Any(x => x is null) ? "thành phần phương sai có dòng null"
            : statistics.Warnings.Concat(snapshot.Classification.ValidationIssues).Any(x => x is null) ? "cảnh báo có dòng null"
            : !Enum.IsDefined(snapshot.Classification.Status) ? "trạng thái phân loại không hợp lệ"
            // Biểu đồ vẽ tỷ lệ × 100: giá trị hữu hạn nhưng tràn số khi nhân cũng không thể do bộ tính ghi.
            : statistics.Components.Any(x => !Finite(x.ContributionRatio) || !Finite(x.StudyVariationRatio) || !Finite(x.ToleranceRatio)) ? "tỷ lệ không hữu hạn"
            : null;

        static bool Finite(double? ratio) => ratio is not double value || double.IsFinite(value * 100);
    }

    /// <summary>§5.4 P-G2..P-G5. Gọi sau khi đã loại phần tử null. "Not Evaluated" có mô hình (ndc vượt phạm vi, CLS-NE-INVALID) là hợp lệ.</summary>
    private static string? Incomplete(GrrAnalysisSnapshot snapshot)
    {
        var (statistics, classification) = (snapshot.Statistics, snapshot.Classification);
        if (!Rows(statistics.Full, FullRows)) return "bảng ANOVA đầy đủ thiếu dòng hoặc sai thứ tự";
        if (statistics.SelectedModel is null)
            return statistics is { Final.Count: 0, Components.Count: 0, GrrRatio: null, NdcRaw: null, SelectionReason: null } &&
                classification is { Status: GrrClassificationStatus.NotEvaluated, RuleId: "CLS-NE-MISSING", NdcInteger: null }
                ? null : "không có mô hình được chọn nhưng vẫn có kết quả";
        var finalRows = statistics.SelectedModel switch { "WITH_INTERACTION" => FullRows, "WITHOUT_INTERACTION" => PooledRows, _ => null };
        return finalRows is null ? "mô hình được chọn không hợp lệ"
            : !Rows(statistics.Final, finalRows) ? "bảng ANOVA cuối thiếu dòng hoặc sai thứ tự"
            : !statistics.Components.Select(x => x.Name).Order(StringComparer.Ordinal).SequenceEqual(ComponentNames.Order(StringComparer.Ordinal))
                ? "thành phần phương sai thiếu hoặc lặp"
            : statistics.GrrRatio is null || statistics.NdcRaw is null ? "thiếu %GRR hoặc ndc"
            : null;

        static bool Rows(IReadOnlyList<AnovaRow> rows, string[] expected) => rows.Select(x => x.Source).SequenceEqual(expected, StringComparer.Ordinal);
    }

    /// <inheritdoc cref="TryReadGrr"/>
    public static bool TryReadArr(string payload, string algorithmVersion, [NotNullWhen(true)] out AttributeResult? result, out string reason)
    {
        return TryRead(payload, Strict, algorithmVersion == AttributeResult.AlgorithmVersion ? x => Defect(x) ?? Incomplete(x) : Defect, out result, out reason);

        static string? Defect(AttributeResult result) => result.Appraisers.Any(x => x is null) ? "danh sách người đánh giá có dòng null" : null;

        // §5.4 P-A1, P-A2. Một người đánh giá, một lần thử và không có mẫu chuẩn (mọi ô bằng 0) là hợp lệ.
        static string? Incomplete(AttributeResult result) => result.Appraisers.Count == 0 ? "không có người đánh giá"
            : new Func<AttributeConfusionMatrix, int>[] { x => x.TrueAccept, x => x.FalseAccept, x => x.FalseReject, x => x.TrueReject }
                .Any(cell => result.Appraisers.Sum(x => (long)cell(x.Confusion)) != cell(result.Confusion))
                ? "tổng của các người đánh giá khác kết quả hệ thống" : null;
    }

    /// <param name="payload">Cột <c>Payload</c> của run.</param>
    /// <param name="options">Bộ đọc nghiêm ngặt.</param>
    /// <param name="defect">Kiểm phần tử null trước khi ghi lại: thuộc tính dẫn xuất (<see cref="AttributeResult"/>) duyệt danh sách và không chịu được null.</param>
    /// <param name="value">Kết quả; null khi không đọc được.</param>
    /// <param name="reason">Vị trí hoặc phần bị hỏng.</param>
    private static bool TryRead<T>(string payload, JsonSerializerOptions options, Func<T, string?> defect, [NotNullWhen(true)] out T? value, out string reason) where T : class
    {
        value = null;
        reason = "";
        try
        {
            value = JsonSerializer.Deserialize<T>(payload, options);
            if (value is null)
            {
                reason = "payload là null";
                return false;
            }
            if (defect(value) is string found)
            {
                value = null;
                reason = found;
                return false;
            }
        }
        catch (JsonException e)
        {
            reason = string.Create(CultureInfo.InvariantCulture,
                $"JSON sai cú pháp hoặc thiếu trường tại {e.Path ?? "$"}, dòng {(e.LineNumber ?? 0) + 1}, byte {e.BytePositionInLine ?? 0}");
            return false;
        }
        catch (Exception e) when (e is NotSupportedException or ArgumentException or InvalidOperationException)
        {
            reason = "không giải mã được (" + e.GetType().Name + ")";
            return false;
        }
        try
        {
            // Bộ ghi payload không ghi được NaN/∞, kể cả ở chỉ số dẫn xuất từ số đếm; ghi lại không được nghĩa là số đã lưu không thể do ứng dụng tạo.
            JsonSerializer.SerializeToUtf8Bytes(value);
            return true;
        }
        catch (ArgumentException)
        {
            value = null;
            reason = "có số không hữu hạn";
            return false;
        }
    }
}
