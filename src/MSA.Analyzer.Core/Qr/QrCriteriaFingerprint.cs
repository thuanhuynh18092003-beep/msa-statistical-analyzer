using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MSA.Analyzer.Core.Qr;

/// <summary>
/// TASK-043 (QR-PASS-CRITERIA v1.1 §5.3, AC-QR-03): phiên bản tiêu chí và dấu vân tay cấu hình tiêu chí.
/// Dấu vân tay = SHA-256 (hex chữ thường, 64 ký tự) của JSON chuẩn hóa UTF-8 chứa <b>đúng</b> bộ tham số [CRIT] §3.3 và §4.4:
/// khóa sắp theo thứ tự ordinal ở mọi cấp, số dạng invariant (số nguyên thập phân; số thực dạng ngắn nhất khứ hồi, <c>-0</c> thành <c>0</c>),
/// danh sách phiên bản sắp ordinal, không khoảng trắng. Không gồm tham số quy trình (<c>RequireExecutor</c>, độ dài lý do, giới hạn tần suất,
/// <c>Qr:Label:*</c>; [SPEC] §8). Không phụ thuộc văn hóa của luồng hay tiến trình.
/// </summary>
public static class QrCriteriaFingerprint
{
    /// <summary>[CRIT] §5.3: chuỗi phiên bản lưu cùng mỗi quyết định và mỗi lần mở/tải tem.</summary>
    public const string CriteriaVersion = "QR-PASS-CRITERIA v1.1";

    /// <summary>JSON chuẩn hóa (chuỗi) của bộ tham số.</summary>
    public static string CanonicalJson(QrCriteriaOptions options) => Encoding.UTF8.GetString(CanonicalJsonUtf8(options));

    /// <summary>SHA-256 của <see cref="CanonicalJson"/>, hex chữ thường.</summary>
    public static string Compute(QrCriteriaOptions options) => Convert.ToHexStringLower(SHA256.HashData(CanonicalJsonUtf8(options)));

    private static byte[] CanonicalJsonUtf8(QrCriteriaOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var g = options.Grr ?? throw new ArgumentException("Thiếu nhóm tham số Grr.", nameof(options));
        var a = options.Arr ?? throw new ArgumentException("Thiếu nhóm tham số Arr.", nameof(options));
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            // Thứ tự khóa viết tay theo ordinal; test kiểm lại bằng cách phân tích JSON (khóa sắp xếp ở mọi cấp).
            w.WriteStartObject();
            w.WritePropertyName("Arr");
            w.WriteStartObject();
            w.WriteBoolean("AllowConditional", a.AllowConditional);
            Versions(w, a.AllowedAlgorithmVersions);
            w.WriteBoolean("Enabled", a.Enabled);
            w.WriteNumber("KappaMin", a.KappaMin + 0.0); // -0 + 0 = +0 (IEEE 754): một biểu diễn duy nhất cho số 0
            w.WriteNumber("MinAppraisers", a.MinAppraisers);
            w.WriteNumber("MinParts", a.MinParts);
            w.WriteNumber("MinTrials", a.MinTrials);
            w.WriteBoolean("RequireFleiss", a.RequireFleiss);
            w.WriteBoolean("UseCiLowerBound", a.UseCiLowerBound);
            w.WriteEndObject();
            w.WritePropertyName("Grr");
            w.WriteStartObject();
            w.WriteBoolean("AllowConditional", g.AllowConditional);
            Versions(w, g.AllowedAlgorithmVersions);
            w.WriteNumber("MinOperators", g.MinOperators);
            w.WriteNumber("MinParts", g.MinParts);
            w.WriteNumber("MinTrials", g.MinTrials);
            w.WriteBoolean("RequireTolerance", g.RequireTolerance);
            w.WriteBoolean("ToleranceGate", g.ToleranceGate);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return buffer.ToArray();
    }

    private static void Versions(Utf8JsonWriter w, IReadOnlyList<string>? versions)
    {
        w.WritePropertyName("AllowedAlgorithmVersions");
        w.WriteStartArray();
        foreach (var v in (versions ?? []).Order(StringComparer.Ordinal)) w.WriteStringValue(v);
        w.WriteEndArray();
    }
}
