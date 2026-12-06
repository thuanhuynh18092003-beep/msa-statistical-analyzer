namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// SP-13, BUG-016: giới hạn kích thước yêu cầu cho các trang nhập tệp (GR&amp;R tối đa 2 MB, AR&amp;R tối đa 5 MiB).
/// <list type="bullet">
/// <item><see cref="MaxRequestBytes"/> (8 MiB): giới hạn của ứng dụng cho một lần gửi. Có dư so với giới hạn tệp, để tệp vượt
/// vừa phải vẫn được đọc hết và báo lỗi tiếng Việt ngay trên trang nhập. Đây cũng là trần đọc/phân tích form.</item>
/// <item><see cref="MaxDrainBytes"/> (30.000.000 B, bằng mặc định <c>MaxRequestBodySize</c> của Kestrel cho mọi trang khác):
/// yêu cầu khai báo <c>Content-Length</c> trong (8 MiB, trần này] được đọc bỏ (không lưu, không phân tích, bộ đệm cố định 64 KiB)
/// rồi mới trả 413, để trình duyệt nhận được trang lỗi tiếng Việt thay cho lỗi kết nối (ERR_CONNECTION_RESET).</item>
/// <item><see cref="DrainTimeout"/> (30 giây): thời gian tối đa đọc bỏ; quá hạn thì cắt kết nối.</item>
/// <item>Vượt <see cref="MaxDrainBytes"/>: trả 413 ngay, không đọc thân; máy khách có thể thấy lỗi kết nối (trần cứng).</item>
/// </list>
/// </summary>
public static class UploadLimits
{
    public const int MaxRequestBytes = 8 * 1024 * 1024;
    public const long MaxDrainBytes = 30_000_000;
    public static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(30);
}
