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
/// </summary>
internal static class RunPayload
{
    private static readonly JsonSerializerOptions Strict = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { RequireStatistics } }
    };

    /// <summary><see cref="GrrResult"/> không có hàm dựng nên tùy chọn trên không bắt được trường thiếu.</summary>
    private static void RequireStatistics(JsonTypeInfo type)
    {
        if (type.Type != typeof(GrrResult)) return;
        foreach (var property in type.Properties)
            if (property.Set is not null) property.IsRequired = true;
    }

    public static GrrAnalysisSnapshot ReadGrr(string payload, RunHeader run) =>
        TryReadGrr(payload, out var snapshot, out var reason) ? snapshot : throw new RunPayloadException(run, reason);

    public static AttributeResult ReadArr(string payload, RunHeader run) =>
        TryReadArr(payload, out var result, out var reason) ? result : throw new RunPayloadException(run, reason);

    public static bool TryReadGrr(string payload, [NotNullWhen(true)] out GrrAnalysisSnapshot? snapshot, out string reason)
    {
        return TryRead(payload, Defect, out snapshot, out reason);

        static string? Defect(GrrAnalysisSnapshot snapshot) => snapshot.Statistics is var statistics && statistics.Full.Concat(statistics.Final).Any(x => x is null) ? "bảng ANOVA có dòng null"
            : statistics.Components.Any(x => x is null) ? "thành phần phương sai có dòng null"
            : statistics.Warnings.Concat(snapshot.Classification.ValidationIssues).Any(x => x is null) ? "cảnh báo có dòng null"
            : !Enum.IsDefined(snapshot.Classification.Status) ? "trạng thái phân loại không hợp lệ"
            // Biểu đồ vẽ tỷ lệ × 100: giá trị hữu hạn nhưng tràn số khi nhân cũng không thể do bộ tính ghi.
            : statistics.Components.Any(x => !Finite(x.ContributionRatio) || !Finite(x.StudyVariationRatio) || !Finite(x.ToleranceRatio)) ? "tỷ lệ không hữu hạn"
            : null;

        static bool Finite(double? ratio) => ratio is not double value || double.IsFinite(value * 100);
    }

    public static bool TryReadArr(string payload, [NotNullWhen(true)] out AttributeResult? result, out string reason) =>
        TryRead(payload, static x => x.Appraisers.Any(a => a is null) ? "danh sách người đánh giá có dòng null" : null, out result, out reason);

    /// <param name="defect">Kiểm phần tử null trước khi ghi lại: thuộc tính dẫn xuất (<see cref="AttributeResult"/>) duyệt danh sách và không chịu được null.</param>
    private static bool TryRead<T>(string payload, Func<T, string?> defect, [NotNullWhen(true)] out T? value, out string reason) where T : class
    {
        value = null;
        reason = "";
        try
        {
            value = JsonSerializer.Deserialize<T>(payload, Strict);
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
