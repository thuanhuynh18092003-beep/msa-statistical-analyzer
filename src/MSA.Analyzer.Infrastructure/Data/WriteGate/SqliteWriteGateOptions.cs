using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace MSA.Analyzer.Infrastructure.Data.WriteGate;

/// <summary>
/// ADR-003 §4.5.4: cấu hình cổng ghi. Giá trị sai làm ứng dụng dừng khi khởi động, thông báo nêu tên khóa (như <c>Analysis:*</c>).
/// </summary>
public sealed record SqliteWriteGateOptions
{
    public const string EnabledKey = "Database:WriteGate:Enabled";
    public const string TimeoutKey = "Database:WriteGate:TimeoutSeconds";
    public const string HoldWarningKey = "Database:WriteGate:HoldWarningMilliseconds";
    /// <summary>
    /// Chế độ bộ canh lệnh ghi (§4.5.8): <c>Throw</c> hoặc <c>Log</c>. Không đặt thì theo môi trường:
    /// Development/Testing ném lỗi, môi trường khác (Production) ghi log Error. Dùng để chạy kiểm thử HTTP (tiến trình Production) ở chế độ ném lỗi.
    /// </summary>
    public const string GuardKey = "Database:WriteGate:Guard";

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan DefaultHoldWarning = TimeSpan.FromMilliseconds(1000);
    /// <summary>§4.5.7(1): đã giữ cổng mà <c>BEGIN IMMEDIATE</c> còn mất hơn mức này thì có tác nhân ngoài cổng giữ khóa ghi.</summary>
    public static readonly TimeSpan DefaultOutsideLockWarning = TimeSpan.FromMilliseconds(200);

    /// <summary><c>false</c>: không xếp hàng, không canh lệnh ghi — trở lại hành vi TASK-031 (công tắc rollback §8).</summary>
    public bool Enabled { get; init; } = true;
    public TimeSpan Timeout { get; init; } = DefaultTimeout;
    public TimeSpan HoldWarning { get; init; } = DefaultHoldWarning;
    public TimeSpan OutsideLockWarning { get; init; } = DefaultOutsideLockWarning;
    /// <summary><c>true</c>: lệnh ghi ngoài cổng làm lệnh đó lỗi (<see cref="InvalidOperationException"/>); <c>false</c>: log Error, không chặn.</summary>
    public bool GuardThrows { get; init; }

    public static SqliteWriteGateOptions FromConfiguration(IConfiguration configuration, string? environmentName) =>
        Read(key => configuration[key], environmentName);

    /// <summary>
    /// Cấu hình cho <see cref="AnalyzerDbContext"/> tạo ngoài DI (công cụ, kiểm thử): đọc cùng các khóa qua biến môi trường
    /// (<c>Database__WriteGate__Enabled</c>…); môi trường lấy từ <c>ASPNETCORE_ENVIRONMENT</c>/<c>DOTNET_ENVIRONMENT</c>, không có thì <c>Testing</c>.
    /// </summary>
    public static SqliteWriteGateOptions FromEnvironmentVariables() =>
        Read(key => Environment.GetEnvironmentVariable(key.Replace(":", "__", StringComparison.Ordinal)),
            Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? "Testing");

    internal static SqliteWriteGateOptions Read(Func<string, string?> get, string? environmentName)
    {
        var enabled = get(EnabledKey) is { } rawEnabled && !string.IsNullOrWhiteSpace(rawEnabled)
            ? bool.TryParse(rawEnabled.Trim(), out var flag) ? flag : throw Invalid(EnabledKey, rawEnabled, "phải là true hoặc false")
            : true;
        var timeout = ReadPositive(get, TimeoutKey) is int seconds ? TimeSpan.FromSeconds(seconds) : DefaultTimeout;
        var hold = ReadPositive(get, HoldWarningKey) is int ms ? TimeSpan.FromMilliseconds(ms) : DefaultHoldWarning;
        var guardThrows = get(GuardKey) is { } rawGuard && !string.IsNullOrWhiteSpace(rawGuard)
            ? rawGuard.Trim().ToUpperInvariant() switch
            {
                "THROW" => true,
                "LOG" => false,
                _ => throw Invalid(GuardKey, rawGuard, "phải là Throw hoặc Log")
            }
            : IsStrictEnvironment(environmentName);
        return new() { Enabled = enabled, Timeout = timeout, HoldWarning = hold, GuardThrows = guardThrows };
    }

    /// <summary>Development và Testing: bộ canh ném lỗi. Môi trường khác (Production, Staging…): ghi log Error.</summary>
    public static bool IsStrictEnvironment(string? environmentName) =>
        string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(environmentName, "Testing", StringComparison.OrdinalIgnoreCase);

    private static int? ReadPositive(Func<string, string?> get, string key)
    {
        var value = get(key);
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0) return number;
        throw Invalid(key, value, "phải là số nguyên dương");
    }

    private static InvalidOperationException Invalid(string key, string value, string rule) =>
        new($"Cấu hình '{key}' = '{value}' không hợp lệ: {rule}.");
}
