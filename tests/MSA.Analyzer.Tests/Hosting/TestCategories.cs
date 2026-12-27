namespace MSA.Analyzer.Tests.Hosting;

/// <summary>
/// DEV-FIX-076 (BUG-080): nhóm test dùng với <c>[Trait("Category", …)]</c>.
/// <para><see cref="Performance"/>: test khẳng định một <b>ngưỡng thời gian</b> của đặc tả (N2 ≤ 3 s của SP-05/AC-10; từ chối quyền &lt; 1 s của ADR-002 §9 mục 4).
/// Ngưỡng là yêu cầu hiệu năng của sản phẩm nên không nới; vì vậy các test này chỉ có nghĩa khi máy không bị chiếm tài nguyên. Hồi quy thường (×2, cổng ghi tắt)
/// chạy cả nhóm này; lượt "dưới tải" (thread pool tiến trình test hoặc tiến trình web con bị chiếm có chủ đích) loại nhóm bằng
/// <c>--filter "Category!=Performance"</c>. Tính chất chức năng tương ứng (ví dụ "từ chối trước khi đọc thân") có test riêng không phụ thuộc đồng hồ.</para>
/// </summary>
internal static class TestCategories
{
    public const string Name = "Category";
    public const string Performance = "Performance";
}
