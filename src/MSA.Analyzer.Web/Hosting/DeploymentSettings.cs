using System.Globalization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// TASK-032 (ADR-004 §4.3–4.5): cấu hình triển khai đọc một lần khi khởi động. Mọi khóa đều có mặc định; giá trị sai làm ứng dụng
/// <b>dừng khi khởi động</b> với thông điệp nêu tên khóa (cùng quy ước với <c>Database:WriteGate:*</c>, <c>deployment.md</c> §6.1).
/// </summary>
public sealed record DeploymentSettings
{
    public const string KeysPathKey = "DataProtection:KeysPath";
    public const string DpapiKey = "DataProtection:ProtectKeysWithDpapi";
    public const string HstsMaxAgeDaysKey = "Hsts:MaxAgeDays";
    public const string CookieSecurePolicyKey = "Cookies:SecurePolicy";
    public const string LogFilePathKey = "Logging:File:Path";
    public const string LogFileSizeLimitKey = "Logging:File:FileSizeLimitBytes";
    public const string LogRetainedDaysKey = "Logging:File:RetainedDays";

    /// <summary>ADR-004 §4.4: tên ứng dụng cố định, để đổi thư mục phát hành (<c>releases\&lt;phiên bản&gt;</c>) không làm mất hiệu lực khóa.</summary>
    public const string ApplicationName = "MSA.Analyzer";
    /// <summary>ADR-004 §4.3: giai đoạn đầu max-age 1 ngày; sau 2 tuần ổn định nâng lên 365 bằng <c>Hsts__MaxAgeDays</c>.</summary>
    public const int DefaultHstsMaxAgeDays = 1;
    /// <summary>ADR-004 §4.5: xoay vòng khi tệp vượt 50 MB (và hằng ngày).</summary>
    public const long DefaultLogFileSizeLimitBytes = 50L * 1024 * 1024;
    /// <summary>PO-T5: giữ log 90 ngày.</summary>
    public const int DefaultLogRetainedDays = 90;

    /// <summary>Thư mục khóa Data Protection (tuyệt đối), hoặc null nếu dùng mặc định của framework (hồ sơ người dùng).</summary>
    public string? KeysPath { get; init; }
    public bool ProtectKeysWithDpapi { get; init; } = true;
    public TimeSpan HstsMaxAge { get; init; } = TimeSpan.FromDays(DefaultHstsMaxAgeDays);
    public CookieSecurePolicy CookieSecurePolicy { get; init; } = CookieSecurePolicy.SameAsRequest;
    /// <summary>Mẫu đường dẫn tệp log Serilog (tuyệt đối, ví dụ <c>D:\MSALogs\msa-.log</c>), hoặc null nếu không ghi tệp.</summary>
    public string? LogFilePath { get; init; }
    public long LogFileSizeLimitBytes { get; init; } = DefaultLogFileSizeLimitBytes;
    public TimeSpan LogRetention { get; init; } = TimeSpan.FromDays(DefaultLogRetainedDays);

    /// <summary>Đọc và kiểm cấu hình. Đường dẫn tương đối được giải theo <paramref name="contentRoot"/>.</summary>
    public static DeploymentSettings Read(IConfiguration configuration, string contentRoot) => new()
    {
        KeysPath = ReadPath(configuration[KeysPathKey], contentRoot),
        ProtectKeysWithDpapi = ReadBool(configuration, DpapiKey) ?? true,
        HstsMaxAge = TimeSpan.FromDays(ReadPositive(configuration, HstsMaxAgeDaysKey) ?? DefaultHstsMaxAgeDays),
        CookieSecurePolicy = ReadCookiePolicy(configuration[CookieSecurePolicyKey]),
        LogFilePath = ReadPath(configuration[LogFilePathKey], contentRoot),
        LogFileSizeLimitBytes = ReadPositive(configuration, LogFileSizeLimitKey) ?? DefaultLogFileSizeLimitBytes,
        LogRetention = TimeSpan.FromDays(ReadPositive(configuration, LogRetainedDaysKey) ?? DefaultLogRetainedDays)
    };

    /// <summary>Thư mục chứa tệp log, hoặc null nếu không ghi tệp.</summary>
    public string? LogDirectory => LogFilePath is null ? null : Path.GetDirectoryName(LogFilePath);

    /// <summary>
    /// ADR-004 §4.4 (SP-15): khóa Data Protection bền vững. <c>SetApplicationName</c> luôn áp dụng; có <see cref="KeysPath"/> thì lưu khóa
    /// vào thư mục đó, trên Windows mã hóa khóa bằng DPAPI (trừ khi <c>DataProtection:ProtectKeysWithDpapi=false</c>).
    /// </summary>
    public void ConfigureDataProtection(IServiceCollection services)
    {
        var builder = services.AddDataProtection().SetApplicationName(ApplicationName);
        if (KeysPath is null) return;
        Directory.CreateDirectory(KeysPath);
        builder.PersistKeysToFileSystem(new DirectoryInfo(KeysPath));
        if (ProtectKeysWithDpapi && OperatingSystem.IsWindows()) builder.ProtectKeysWithDpapi();
    }

    private static string? ReadPath(string? value, string contentRoot) =>
        string.IsNullOrWhiteSpace(value) ? null : Path.GetFullPath(Path.Combine(contentRoot, value.Trim()));

    private static bool? ReadBool(IConfiguration configuration, string key)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value)) return null;
        return bool.TryParse(value.Trim(), out var flag) ? flag : throw Invalid(key, value, "phải là true hoặc false");
    }

    private static int? ReadPositive(IConfiguration configuration, string key)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0) return number;
        throw Invalid(key, value, "phải là số nguyên dương");
    }

    private static CookieSecurePolicy ReadCookiePolicy(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return CookieSecurePolicy.SameAsRequest;
        return value.Trim().ToUpperInvariant() switch
        {
            "SAMEASREQUEST" => CookieSecurePolicy.SameAsRequest,
            "ALWAYS" => CookieSecurePolicy.Always,
            _ => throw Invalid(CookieSecurePolicyKey, value, "phải là SameAsRequest hoặc Always")
        };
    }

    private static InvalidOperationException Invalid(string key, string value, string rule) =>
        new($"Cấu hình '{key}' = '{value}' không hợp lệ: {rule}.");
}
