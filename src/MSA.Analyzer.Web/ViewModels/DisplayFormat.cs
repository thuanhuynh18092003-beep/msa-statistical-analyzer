using System.Globalization;

namespace MSA.Analyzer.Web.ViewModels;

/// <summary>
/// BUG-012: một định dạng thời điểm chạy phân tích dùng chung cho Lịch sử, Results GR&amp;R/AR&amp;R và báo cáo
/// (xem trước, PDF, Excel). Giá trị lưu trữ vẫn là UTC; hiển thị theo vi-VN <c>dd/MM/yyyy HH:mm:ss</c>, không đổi sang giờ địa phương.
/// </summary>
public static class DisplayFormat
{
    public const string TimestampPattern = "dd/MM/yyyy HH:mm:ss";
    private static readonly CultureInfo Vietnamese = CultureInfo.GetCultureInfo("vi-VN");

    /// <summary>Ví dụ <c>05/12/2026 16:30:50</c>. Dùng ở nơi nhãn cột/dòng đã ghi "(UTC)".</summary>
    public static string UtcTimestamp(DateTime utc) => utc.ToString(TimestampPattern, Vietnamese);

    /// <summary>Ví dụ <c>05/12/2026 16:30:50 UTC</c>. Dùng ở nơi không có nhãn múi giờ riêng.</summary>
    public static string UtcTimestampWithZone(DateTime utc) => UtcTimestamp(utc) + " UTC";
}
