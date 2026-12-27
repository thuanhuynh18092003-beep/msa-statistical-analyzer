using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace MSA.Analyzer.Infrastructure.Qr;

/// <summary>
/// TASK-044 (SPEC-QR-PRINT v1.1 §8, ADR-007 §31, AC-QR-12): cấu hình quy trình tem QR đọc lúc khởi động. Giá trị sai → lỗi khởi động nêu tên khóa
/// và quy tắc, không in giá trị (như <c>Analysis:*</c>, ADR-004 §4.7).
/// <list type="bullet">
/// <item><c>Qr:Enabled</c> (mặc định <c>false</c>): <c>false</c> thì mọi handler đề nghị/phê duyệt (và mở tem, in lại, thu hồi ở TASK-045/046) trả 404.</item>
/// <item><c>Qr:PublicBaseUrl</c>: bắt buộc khi <c>Qr:Enabled=true</c> — <c>https://</c> + tên máy chủ có trong <c>AllowedHosts</c> (khớp đúng tên
/// hoặc mẫu <c>*.miền</c>; <c>*</c> không tính), không đường dẫn con, truy vấn, phần <c>#</c>, thông tin đăng nhập; cổng khác 443 chỉ khi
/// <c>AllowedHosts</c> có đúng mục <c>tên:cổng</c>. Không lấy từ header <c>Host</c>.</item>
/// <item><c>Qr:Approval:ReasonMinLength</c> (10), <c>Qr:Approval:ConditionalReasonMinLength</c> (20): số nguyên 1..<see cref="ReasonMaxLength"/>.</item>
/// <item><c>Qr:Label:*</c> (TASK-045): <see cref="QrLabelOptions"/>, chỉ kiểm khi <c>Qr:Enabled=true</c> (ADR-007 §31).</item>
/// </list>
/// Khóa con <c>Qr:Criteria:*</c> do Core kiểm (<c>QrCriteriaOptions</c>); <c>Qr:Reprint:*</c> thuộc TASK-046 (chưa đọc ở đây).
/// Khóa lạ ở gốc <c>Qr:</c>, dưới <c>Qr:Approval:</c> hoặc (khi bật) dưới <c>Qr:Label:</c> → lỗi khởi động. Kích thước module QR kiểm ở tầng Web
/// (cần thư viện QR).
/// </summary>
public sealed record QrOptions
{
    public const string Section = "Qr";
    public const string EnabledKey = "Qr:Enabled";
    public const string PublicBaseUrlKey = "Qr:PublicBaseUrl";
    public const string ReasonMinLengthKey = "Qr:Approval:ReasonMinLength";
    public const string ConditionalReasonMinLengthKey = "Qr:Approval:ConditionalReasonMinLength";

    /// <summary>Độ dài tối đa của lý do người dùng nhập (khớp cột <c>QrApprovalEvents.Reason</c>).</summary>
    public const int ReasonMaxLength = 500;

    /// <summary>Tiền tố URL tra cứu trong QR ([SPEC] §4.1, AC-QR-12: <c>Qr:PublicBaseUrl + "/q/" + mã</c>).</summary>
    public const string LookupPathPrefix = "/q/";

    /// <summary>Nhóm khóa con được phép dưới <c>Qr:</c> (đọc ở nơi khác).</summary>
    private static readonly string[] Subsections = ["Criteria", "Approval", "Label", "Reprint"];

    public bool Enabled { get; init; }

    /// <summary>Đã chuẩn hóa: bỏ <c>/</c> cuối. Rỗng khi <see cref="Enabled"/> = false và không cấu hình.</summary>
    public string PublicBaseUrl { get; init; } = "";

    public int ReasonMinLength { get; init; } = 10;
    public int ConditionalReasonMinLength { get; init; } = 20;
    public QrLabelOptions Label { get; init; } = new();

    public static QrOptions Disabled { get; } = new();

    /// <summary>URL tra cứu chụp vào QR của tem (<c>Labels.QrPayload</c>).</summary>
    public string LookupUrl(string lookupCode) => PublicBaseUrl + LookupPathPrefix + lookupCode;

    public static QrOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var errors = new List<string>();
        var section = configuration.GetSection(Section);
        foreach (var child in section.GetChildren())
        {
            if (child.Key.Equals("Enabled", StringComparison.OrdinalIgnoreCase) || child.Key.Equals("PublicBaseUrl", StringComparison.OrdinalIgnoreCase)) continue;
            if (Subsections.Contains(child.Key, StringComparer.OrdinalIgnoreCase) && child.Value is null) continue;
            errors.Add($"Cấu hình '{Section}:{child.Key}' không được hỗ trợ (khóa lạ hoặc viết sai tên).");
        }
        foreach (var child in configuration.GetSection("Qr:Approval").GetChildren())
            if (!child.Key.Equals("ReasonMinLength", StringComparison.OrdinalIgnoreCase) &&
                !child.Key.Equals("ConditionalReasonMinLength", StringComparison.OrdinalIgnoreCase))
                errors.Add($"Cấu hình 'Qr:Approval:{child.Key}' không được hỗ trợ (khóa lạ hoặc viết sai tên).");

        var enabled = false;
        var enabledValue = configuration[EnabledKey];
        if (!string.IsNullOrWhiteSpace(enabledValue) && !bool.TryParse(enabledValue.Trim(), out enabled))
            errors.Add($"Cấu hình '{EnabledKey}' không hợp lệ: phải là true hoặc false.");
        var reason = Length(errors, configuration, ReasonMinLengthKey, 10);
        var conditional = Length(errors, configuration, ConditionalReasonMinLengthKey, 20);

        var baseUrl = "";
        var label = new QrLabelOptions();
        if (enabled)
        {
            label = QrLabelOptions.Read(configuration, errors);
            var configured = configuration[PublicBaseUrlKey];
            if (string.IsNullOrWhiteSpace(configured))
                errors.Add($"Cấu hình '{PublicBaseUrlKey}' bắt buộc khi '{EnabledKey}' = true: đặt https:// + tên DNS cố định của máy chủ (có trong AllowedHosts).");
            else if (ValidateBaseUrl(configured, configuration["AllowedHosts"]) is { } rule)
                errors.Add($"Cấu hình '{PublicBaseUrlKey}' không hợp lệ: {rule}");
            else
                baseUrl = configured.Trim().TrimEnd('/');
        }
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(" ", errors));
        return new QrOptions { Enabled = enabled, PublicBaseUrl = baseUrl, ReasonMinLength = reason, ConditionalReasonMinLength = conditional, Label = label };
    }

    private static int Length(List<string> errors, IConfiguration configuration, string key, int fallback)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 1 && number <= ReasonMaxLength)
            return number;
        errors.Add($"Cấu hình '{key}' không hợp lệ: phải là số nguyên từ 1 đến {ReasonMaxLength}.");
        return fallback;
    }

    /// <summary>Quy tắc bị vi phạm (câu tiếng Việt, không chứa giá trị), hoặc null nếu hợp lệ.</summary>
    internal static string? ValidateBaseUrl(string configured, string? allowedHosts)
    {
        var value = configured.Trim();
        const string Shape = "phải là https:// + tên máy chủ, không có đường dẫn con, truy vấn, phần '#' hay thông tin đăng nhập.";
        if (value.Any(c => c > 0x7E || c < 0x21)) return "chỉ được chứa ký tự ASCII in được, không khoảng trắng.";
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return Shape;
        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 || value.Contains('#') || value.Contains('?') ||
            uri.AbsolutePath != "/" || string.IsNullOrEmpty(uri.Host) || uri.HostNameType is UriHostNameType.Unknown)
            return Shape;
        // Đường dẫn "/" chỉ được là dấu "/" cuối (không có "//", "/." …).
        var afterAuthority = value[(value.IndexOf("//", StringComparison.Ordinal) + 2)..];
        var slash = afterAuthority.IndexOf('/');
        if (slash >= 0 && afterAuthority[slash..] != "/") return Shape;
        if (LookupLengthFor(value.TrimEnd('/')) > Entities.Label.QrPayloadMaxLength)
            return $"quá dài (URL tra cứu của tem phải không quá {Entities.Label.QrPayloadMaxLength} ký tự).";
        var entries = (allowedHosts ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var host = uri.IdnHost;
        var hostMatch = entries.Any(e => HostMatches(StripPort(e), host));
        if (!hostMatch) return "tên máy chủ phải có trong AllowedHosts (khớp đúng tên hoặc mẫu *.miền; '*' không tính).";
        if (!uri.IsDefaultPort &&
            !entries.Any(e => e.EndsWith(":" + uri.Port.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) && HostMatches(StripPort(e), host)))
            return "cổng khác 443 chỉ dùng được khi AllowedHosts có đúng mục tên:cổng.";
        return null;
    }

    internal static int LookupLengthFor(string baseUrl) => baseUrl.Length + LookupPathPrefix.Length + Entities.Label.LookupCodeLength;

    private static string StripPort(string entry)
    {
        if (entry.StartsWith('[')) return entry.IndexOf(']') is var end and > 0 ? entry[..(end + 1)] : entry;
        var colon = entry.LastIndexOf(':');
        return colon > 0 && entry.IndexOf(':') == colon ? entry[..colon] : entry;
    }

    private static bool HostMatches(string entry, string host)
    {
        if (entry == "*" || entry.Length == 0) return false;
        var normalized = entry.Trim('[', ']');
        var target = host.Trim('[', ']');
        if (normalized.StartsWith("*.", StringComparison.Ordinal))
            return target.EndsWith(normalized[1..], StringComparison.OrdinalIgnoreCase) && target.Length > normalized.Length - 1;
        return string.Equals(normalized, target, StringComparison.OrdinalIgnoreCase);
    }
}
