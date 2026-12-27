using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace MSA.Analyzer.Infrastructure.Qr;

/// <summary>
/// TASK-045 (SPEC-QR-PRINT v1.1 §4.4, §8; AC-QR-42): <c>Qr:Label:*</c>. Kích thước là số thập phân viết bằng dấu chấm (tối đa 2 chữ số lẻ),
/// không phụ thuộc văn hóa của máy chủ. Giá trị sai → lỗi khởi động nêu tên khóa và quy tắc, không in giá trị.
/// </summary>
public sealed record QrLabelOptions
{
    public const string Section = "Qr:Label";
    public const string WidthKey = "Qr:Label:WidthMm";
    public const string HeightKey = "Qr:Label:HeightMm";
    public const string MarginKey = "Qr:Label:MarginMm";
    public const string IncludeMetricsKey = "Qr:Label:IncludeMetrics";
    public const string RenderLimitKey = "Qr:Label:RenderMaxPerUserPerHour";

    public const int MaxRenderLimit = 1000;

    public decimal WidthMm { get; init; } = 50m;
    public decimal HeightMm { get; init; } = 30m;
    public decimal MarginMm { get; init; } = 2m;
    /// <summary>In %GRR, ndc, %Tolerance trên tem ([SPEC] §4.2).</summary>
    public bool IncludeMetrics { get; init; } = true;
    public int RenderMaxPerUserPerHour { get; init; } = 10;

    internal static QrLabelOptions Read(IConfiguration configuration, List<string> errors)
    {
        string[] known = [WidthKey, HeightKey, MarginKey, IncludeMetricsKey, RenderLimitKey];
        foreach (var child in configuration.GetSection(Section).GetChildren())
            if (!known.Contains(child.Path, StringComparer.OrdinalIgnoreCase))
                errors.Add($"Cấu hình '{Section}:{child.Key}' không được hỗ trợ (khóa lạ hoặc viết sai tên).");
        var defaults = new QrLabelOptions();

        decimal Millimetres(string key, decimal fallback, int min, int max)
        {
            var value = configuration[key];
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            if (decimal.TryParse(value.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) &&
                number >= min && number <= max && decimal.Round(number, 2) == number)
                return number;
            errors.Add($"Cấu hình '{key}' không hợp lệ: phải là số từ {min} đến {max} (mm), dấu thập phân là dấu chấm, tối đa 2 chữ số lẻ.");
            return fallback;
        }

        var metrics = defaults.IncludeMetrics;
        if (configuration[IncludeMetricsKey] is { } flag && !string.IsNullOrWhiteSpace(flag) && !bool.TryParse(flag.Trim(), out metrics))
            errors.Add($"Cấu hình '{IncludeMetricsKey}' không hợp lệ: phải là true hoặc false.");
        var limit = defaults.RenderMaxPerUserPerHour;
        if (configuration[RenderLimitKey] is { } count && !string.IsNullOrWhiteSpace(count) &&
            !(int.TryParse(count.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out limit) && limit is >= 1 and <= MaxRenderLimit))
            errors.Add($"Cấu hình '{RenderLimitKey}' không hợp lệ: phải là số nguyên từ 1 đến {MaxRenderLimit}.");
        return new QrLabelOptions
        {
            WidthMm = Millimetres(WidthKey, defaults.WidthMm, 30, 150),
            HeightMm = Millimetres(HeightKey, defaults.HeightMm, 20, 100),
            MarginMm = Millimetres(MarginKey, defaults.MarginMm, 1, 10),
            IncludeMetrics = metrics,
            RenderMaxPerUserPerHour = limit
        };
    }
}
