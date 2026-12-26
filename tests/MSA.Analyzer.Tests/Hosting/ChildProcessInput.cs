using System.Diagnostics;

namespace MSA.Analyzer.Tests.Hosting;

/// <summary>
/// DEV-FIX-063 (BUG-063): ghi stdin cho tiến trình con của test rồi đóng stdin, chịu được trường hợp tiến trình con đã thoát
/// (hoặc đã đóng stdin) mà không đọc.
/// <list type="bullet">
/// <item>Lệnh một lần từ chối đối số sai (mã 2) trước khi đọc stdin là hành vi đúng. Lệnh ghi bất đồng bộ lên pipe đi qua thread pool;
/// khi pool bị chiếm, lệnh ghi có thể tới sau lúc tiến trình con thoát và nhận <see cref="IOException"/> ("The pipe is being closed").
/// Lỗi đó không nói gì về sản phẩm nên không được làm đỏ test.</item>
/// <item>Chỉ bỏ qua <see cref="IOException"/> của pipe stdin. Mọi khẳng định của ca (mã thoát, thông điệp, tệp, CSDL) vẫn chạy sau đó:
/// nếu tiến trình con lẽ ra phải đọc stdin (ví dụ câu xác nhận "CO") mà không nhận được thì mã thoát/đầu ra sai và ca vẫn đỏ.</item>
/// </list>
/// </summary>
internal static class ChildProcessInput
{
    /// <summary>Ghi <paramref name="stdin"/> (nếu có) thành một dòng rồi đóng stdin. Trả về false nếu pipe đã đóng phía tiến trình con.</summary>
    public static async Task<bool> WriteLineAndCloseAsync(Process process, string? stdin)
    {
        try
        {
            if (stdin is not null) await process.StandardInput.WriteLineAsync(stdin);
            process.StandardInput.Close();
            return true;
        }
        catch (IOException)
        {
            // Pipe đã đóng phía tiến trình con. Đóng đầu ghi; lần flush lại (nếu còn dữ liệu đệm) cũng lỗi cùng lý do nên bỏ qua.
            try { process.StandardInput.Dispose(); }
            catch (IOException) { }
            return false;
        }
    }
}
