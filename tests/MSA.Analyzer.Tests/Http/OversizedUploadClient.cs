using System.Net.Sockets;
using System.Text;

namespace MSA.Analyzer.Tests.Http;

/// <summary>
/// Máy khách TCP thô cho test 413 "thân khai báo lớn hơn trần đọc bỏ" (<c>HttpHardeningTests.Upload_OverRequestLimit_Returns413VietnamesePage</c>).
/// <para>BUG-041 (TASK-036): máy chủ trả 413 ngay rồi đóng kết nối khi thân chưa đọc hết. Phần thân máy khách đã gửi mà máy chủ không đọc
/// làm ngăn xếp TCP gửi RST; trên Windows RST có thể hủy cả dữ liệu phản hồi đang nằm trong bộ đệm nhận trước khi test kịp đọc,
/// nên <c>ReadAsync</c> ném <see cref="IOException"/> khi chưa có byte nào (FAIL giả). Cách xử lý, chỉ ở phía test:</para>
/// <list type="number">
/// <item>Bắt đầu đọc phản hồi <b>song song</b> ngay sau khi gửi header, trước khi gửi phần thân, để byte phản hồi được lấy khỏi socket
/// ngay khi tới (giảm cửa sổ tranh chấp); lỗi ghi phần thân vì máy chủ đã đóng là bình thường, không làm FAIL.</item>
/// <item>Nếu kết nối vẫn bị hủy (<see cref="IOException"/>) trước khi nhận được byte nào, thử lại cả trình tự trên kết nối mới, tối đa
/// <c>attempts</c> lần. Hết số lần mà lần nào cũng bị hủy sớm thì FAIL. Không bỏ qua trường hợp nào khác: máy chủ đóng êm mà không trả
/// gì, hoặc trả mã khác 413, vẫn FAIL ở khẳng định của test.</item>
/// </list>
/// </summary>
internal static class OversizedUploadClient
{
    public const int DefaultAttempts = 5;

    /// <summary>Kết quả một lần gửi: văn bản phản hồi (UTF-8) và kết nối có bị hủy trước khi nhận byte nào hay không.</summary>
    public sealed record Attempt(string Text, bool AbortedBeforeAnyByte, string? Error);

    /// <summary>Gửi header (<c>Content-Length</c> = <paramref name="declaredLength"/>) và 16 KiB thân; trả phản hồi của lần đầu không bị hủy sớm.</summary>
    public static async Task<(string Text, IReadOnlyList<Attempt> Attempts)> SendAsync(string host, int port, string authority, string path,
        long declaredLength, int attempts = DefaultAttempts, string extraHeaders = "")
    {
        var history = new List<Attempt>();
        for (var i = 1; i <= attempts; i++)
        {
            var attempt = await SendOnceAsync(host, port, authority, path, declaredLength, extraHeaders);
            history.Add(attempt);
            if (!attempt.AbortedBeforeAnyByte) return (attempt.Text, history);
            if (i < attempts) await Task.Delay(50 * i);
        }
        Assert.Fail($"Kết nối bị hủy trước khi nhận được byte phản hồi nào ở cả {attempts} lần gửi: " +
            string.Join(" | ", history.Select(a => a.Error)));
        throw new InvalidOperationException("Không tới được.");
    }

    /// <param name="extraHeaders">TASK-034: dòng header bổ sung, mỗi dòng kết thúc bằng CRLF (ví dụ cookie đăng nhập).</param>
    public static async Task<Attempt> SendOnceAsync(string host, int port, string authority, string path, long declaredLength, string extraHeaders = "")
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(host, port);
        await using var stream = tcp.GetStream();
        var head = $"POST {path} HTTP/1.1\r\nHost: {authority}\r\n" + extraHeaders +
            "Content-Type: multipart/form-data; boundary=msa\r\n" +
            $"Content-Length: {declaredLength}\r\nConnection: close\r\n\r\n" +
            "--msa\r\nContent-Disposition: form-data; name=\"Upload\"; filename=\"lon.csv\"\r\n\r\n";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), timeout.Token);
        }
        catch (IOException e)
        {
            return new("", true, e.Message);
        }
        var buffer = new MemoryStream();
        var reading = ReadToEndAsync(stream, buffer, timeout.Token);
        try
        {
            await stream.WriteAsync(new byte[16 * 1024], timeout.Token);
        }
        catch (IOException)
        {
            // Máy chủ đã trả lời và đóng trước khi nhận hết phần thân: đúng hành vi, phản hồi vẫn được đọc ở trên.
        }
        var error = await reading;
        var bytes = buffer.ToArray();
        return new(Encoding.UTF8.GetString(bytes), bytes.Length == 0 && error is not null, error);
    }

    private static async Task<string?> ReadToEndAsync(Stream stream, MemoryStream buffer, CancellationToken ct)
    {
        var chunk = new byte[8192];
        try
        {
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0) buffer.Write(chunk, 0, read);
            return null;
        }
        catch (IOException e)
        {
            // Kết nối bị hủy (RST). Nếu đã có byte phản hồi thì dùng phần đã nhận (như trước BUG-041).
            return e.Message;
        }
    }
}
