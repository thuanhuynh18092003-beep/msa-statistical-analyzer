namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// SP-13: giới hạn kích thước yêu cầu cho các trang nhập tệp (GR&amp;R tối đa 2 MB, AR&amp;R tối đa 5 MiB).
/// Giới hạn yêu cầu được đặt cao hơn giới hạn tệp có chủ đích, để máy chủ đọc hết tệp vượt giới hạn vừa phải
/// và hiển thị thông báo tiếng Việt ngay trên trang nhập. Yêu cầu vượt mức này nhận trang 413 tiếng Việt
/// (trình duyệt còn được chặn trước bằng kiểm tra kích thước tệp phía máy khách).
/// Vẫn thấp hơn mặc định 30 MB của Kestrel.
/// </summary>
public static class UploadLimits
{
    public const int MaxRequestBytes = 8 * 1024 * 1024;
}
