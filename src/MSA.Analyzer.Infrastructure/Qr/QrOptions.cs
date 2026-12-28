using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace MSA.Analyzer.Infrastructure.Qr;

/// <summary>
/// TASK-044 (SPEC-QR-PRINT v1.1 §8, ADR-007 §31, AC-QR-12): cấu hình quy trình tem QR đọc lúc khởi động. Giá trị sai → lỗi khởi động nêu tên khóa
/// và quy tắc, không in giá trị (như <c>Analysis:*</c>, ADR-004 §4.7).
/// <list type="bullet">
/// <item><c>Qr:Enabled</c> (mặc định <c>false</c>): <c>false</c> thì mọi handler đề nghị/phê duyệt (và mở tem, in lại, thu hồi ở TASK-045/046) trả 404.</item>
/// <item><c>Qr:PublicBaseUrl</c>: bắt buộc khi <c>Qr:Enabled=true</c> — <c>https://</c> + tên máy chủ có trong <c>AllowedHosts</c> (khớp đúng tên
/// hoặc mẫu <c>*.miền</c>; <c>*</c> không tính), không đường dẫn con, truy vấn, phần <c>#</c>, thông tin đăng nhập. BUG-081 (ADR-007 §31): mục tên máy chủ phải
/// <b>không có cổng</b> (bộ lọc Host không khớp mục có cổng); cổng khác 443 cần <b>thêm</b> đúng mục <c>tên:cổng</c> làm dấu xác nhận. Không lấy từ
/// header <c>Host</c>.</item>
/// <item><c>Qr:Approval:ReasonMinLength</c> (10), <c>Qr:Approval:ConditionalReasonMinLength</c> (20): số nguyên 1..<see cref="ReasonMaxLength"/>.</item>
/// <item><c>Qr:Label:*</c> (TASK-045): <see cref="QrLabelOptions"/>, chỉ kiểm khi <c>Qr:Enabled=true</c> (ADR-007 §31).</item>
/// <item><c>Qr:Reprint:*</c> (TASK-046): <c>ReasonMinLength</c> (10), <c>MaxPerUserPerHour</c> (10), <c>MaxPerRunPerDay</c> (3).</item>
/// </list>
/// Khóa con <c>Qr:Criteria:*</c> do Core kiểm (<c>QrCriteriaOptions</c>).
/// Khóa lạ ở gốc <c>Qr:</c>, dưới <c>Qr:Approval:</c>, <c>Qr:Reprint:</c> hoặc (khi bật) dưới <c>Qr:Label:</c> → lỗi khởi động, kể cả khóa lồng dưới một
/// khóa đúng (<c>Qr:Label:MarginMm:Zzz</c>, QS-45-1) hoặc dưới nhóm lạ (<c>Qr:Zzz:A:B</c>, QS-46-2). Kích thước module QR kiểm ở tầng Web
/// (cần thư viện QR).
/// </summary>
public sealed record QrOptions
{
    public const string Section = "Qr";
    public const string EnabledKey = "Qr:Enabled";
    public const string PublicBaseUrlKey = "Qr:PublicBaseUrl";
    public const string ReasonMinLengthKey = "Qr:Approval:ReasonMinLength";
    public const string ConditionalReasonMinLengthKey = "Qr:Approval:ConditionalReasonMinLength";

    public const string ReprintReasonMinLengthKey = "Qr:Reprint:ReasonMinLength";
    public const string ReprintUserLimitKey = "Qr:Reprint:MaxPerUserPerHour";
    public const string ReprintRunLimitKey = "Qr:Reprint:MaxPerRunPerDay";

    /// <summary>Giới hạn lớn nhất cấu hình được cho số lần in lại.</summary>
    public const int MaxReprintLimit = 1000;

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
    /// <summary>[SPEC] §3.5, PO-QR-22.</summary>
    public int ReprintReasonMinLength { get; init; } = 10;
    public int ReprintMaxPerUserPerHour { get; init; } = 10;
    public int ReprintMaxPerRunPerDay { get; init; } = 3;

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
            if (Subsections.Contains(child.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (child.Value is not null) errors.Add(UnknownKey(child));
                continue;
            }
            // DEV-FIX-085 (QS-46-2): nhóm lạ cũng nêu đủ tên khóa ở mọi độ sâu.
            Unknown(errors, child, []);
        }
        UnknownKeys(errors, section.GetSection("Enabled"), [EnabledKey]);
        UnknownKeys(errors, section.GetSection("PublicBaseUrl"), [PublicBaseUrlKey]);
        UnknownKeys(errors, section.GetSection("Approval"), [ReasonMinLengthKey, ConditionalReasonMinLengthKey]);
        UnknownKeys(errors, section.GetSection("Reprint"), [ReprintReasonMinLengthKey, ReprintUserLimitKey, ReprintRunLimitKey]);

        var enabled = false;
        var enabledValue = configuration[EnabledKey];
        if (!string.IsNullOrWhiteSpace(enabledValue) && !bool.TryParse(enabledValue.Trim(), out enabled))
            errors.Add($"Cấu hình '{EnabledKey}' không hợp lệ: phải là true hoặc false.");
        var reason = Length(errors, configuration, ReasonMinLengthKey, 10);
        var conditional = Length(errors, configuration, ConditionalReasonMinLengthKey, 20);
        var reprintReason = Length(errors, configuration, ReprintReasonMinLengthKey, 10);
        var reprintUser = Length(errors, configuration, ReprintUserLimitKey, 10, MaxReprintLimit);
        var reprintRun = Length(errors, configuration, ReprintRunLimitKey, 3, MaxReprintLimit);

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
        return new QrOptions
        {
            Enabled = enabled, PublicBaseUrl = baseUrl, ReasonMinLength = reason, ConditionalReasonMinLength = conditional, Label = label,
            ReprintReasonMinLength = reprintReason, ReprintMaxPerUserPerHour = reprintUser, ReprintMaxPerRunPerDay = reprintRun
        };
    }

    /// <summary>
    /// QS-45-1: báo mọi khóa dưới <paramref name="section"/> không thuộc <paramref name="known"/>. Khóa đúng mà lại có khóa con (viết nhầm cấp) thì
    /// báo khóa con ở mọi độ sâu; <c>GetChildren</c> chỉ một cấp không thấy được chúng.
    /// </summary>
    internal static void UnknownKeys(List<string> errors, IConfigurationSection section, IReadOnlyCollection<string> known)
    {
        foreach (var child in section.GetChildren()) Unknown(errors, child, known);
    }

    /// <summary>Báo <paramref name="key"/> nếu lạ và có giá trị (hoặc không có khóa con), rồi mọi khóa lạ dưới nó.</summary>
    private static void Unknown(List<string> errors, IConfigurationSection key, IReadOnlyCollection<string> known)
    {
        if (!known.Contains(key.Path, StringComparer.OrdinalIgnoreCase) && (key.Value is not null || !key.GetChildren().Any()))
            errors.Add(UnknownKey(key));
        UnknownKeys(errors, key, known);
    }

    private static string UnknownKey(IConfigurationSection key) => $"Cấu hình '{key.Path}' không được hỗ trợ (khóa lạ hoặc viết sai tên).";

    private static int Length(List<string> errors, IConfiguration configuration, string key, int fallback, int max = ReasonMaxLength)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 1 && number <= max)
            return number;
        errors.Add($"Cấu hình '{key}' không hợp lệ: phải là số nguyên từ 1 đến {max}.");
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
        // BUG-081: tách mục đúng như Host Filtering của ASP.NET Core (không cắt khoảng trắng), để cấu hình được chấp nhận thì Host của URL này qua được bộ lọc.
        var entries = (allowedHosts ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        var host = uri.HostNameType == UriHostNameType.IPv6 ? "[" + uri.IdnHost.Trim('[', ']') + "]" : uri.IdnHost;
        var named = entries.Any(e => HostMatches(e, host));
        if (uri.IsDefaultPort)
            return named ? null : "tên máy chủ phải có trong AllowedHosts, viết không kèm cổng (khớp đúng tên hoặc mẫu *.miền; '*' không tính).";
        // Dấu xác nhận: đúng mục tên:cổng, không nhận mẫu *.miền:cổng (ADR-007 §31).
        var confirmed = entries.Contains(host + ":" + uri.Port.ToString(CultureInfo.InvariantCulture), StringComparer.OrdinalIgnoreCase);
        return named && confirmed ? null
            : "cổng khác 443 cần đủ hai mục trong AllowedHosts: (1) tên máy chủ không kèm cổng (hoặc mẫu *.miền; '*' không tính) và (2) đúng mục tên:cổng.";
    }

    internal static int LookupLengthFor(string baseUrl) => baseUrl.Length + LookupPathPrefix.Length + Entities.Label.LookupCodeLength;

    /// <summary>Mục có cổng không bao giờ khớp: tên máy chủ không chứa phần <c>:cổng</c>.</summary>
    private static bool HostMatches(string entry, string host)
    {
        if (entry.StartsWith("*.", StringComparison.Ordinal))
            return host.EndsWith(entry[1..], StringComparison.OrdinalIgnoreCase) && host.Length > entry.Length - 1;
        return string.Equals(entry, host, StringComparison.OrdinalIgnoreCase);
    }
}
