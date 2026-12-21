using System.Net;
using System.Net.Sockets;
using System.Text;
using MSA.Analyzer.Tests.Http;

namespace MSA.Analyzer.Tests.Task036;

/// <summary>
/// BUG-041 (TASK-036): mô phỏng tất định đường "máy chủ hủy kết nối (RST) trước khi máy khách đọc được byte nào" bằng máy chủ TCP giả
/// trên loopback, để chứng minh: (1) cách đọc cũ của test 413 FAIL giả ở đường này; (2) <see cref="OversizedUploadClient"/> thử lại và
/// vẫn khẳng định phản hồi 413; (3) nếu máy chủ không bao giờ trả phản hồi thì vẫn FAIL (không nới ý nghĩa kiểm).
/// </summary>
public sealed class Bug041OversizedUploadClientTests
{
    private const string Response413 =
        "HTTP/1.1 413 Payload Too Large\r\nContent-Type: text/html; charset=utf-8\r\nConnection: close\r\n\r\n" +
        "<html lang=\"vi\"><p>Dữ liệu gửi lên vượt giới hạn dung lượng (mỗi lần gửi tối đa 8 MiB).</p></html>";

    /// <summary>Máy chủ giả: <paramref name="abortFirst"/> kết nối đầu bị RST ngay sau khi đọc header; các kết nối sau nhận 413 rồi RST.</summary>
    private sealed class FakeServer : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly Task loop;
        public int Connections;
        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        public FakeServer(int abortFirst)
        {
            listener.Start();
            loop = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    Socket socket;
                    try { socket = await listener.AcceptSocketAsync(stop.Token); }
                    catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { return; }
                    var index = Interlocked.Increment(ref Connections);
                    _ = Task.Run(() => ServeAsync(socket, index <= abortFirst));
                }
            });
        }

        private static async Task ServeAsync(Socket socket, bool abort)
        {
            try
            {
                var received = new StringBuilder();
                var chunk = new byte[4096];
                while (!received.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    var read = await socket.ReceiveAsync(chunk, SocketFlags.None);
                    if (read == 0) break;
                    received.Append(Encoding.ASCII.GetString(chunk, 0, read));
                }
                if (!abort)
                {
                    await socket.SendAsync(Encoding.UTF8.GetBytes(Response413), SocketFlags.None);
                    await Task.Delay(300);
                }
            }
            catch (SocketException) { }
            finally
            {
                // Đóng có RST (linger 0) khi còn dữ liệu chưa đọc: như máy chủ trả 413 sớm rồi đóng.
                try { socket.LingerState = new LingerOption(true, 0); } catch (SocketException) { }
                socket.Close();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            listener.Stop();
            await loop;
            stop.Dispose();
        }
    }

    /// <summary>Cách đọc của test trước TASK-036 (gửi hết rồi mới đọc, chỉ bỏ qua lỗi khi đã có byte): tái hiện BUG-041 một cách tất định.</summary>
    private static async Task<string> OldClientAsync(int port)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        await using var stream = tcp.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes("POST /x HTTP/1.1\r\nHost: x\r\nContent-Length: 999999999\r\nConnection: close\r\n\r\n"));
        await Task.Delay(200); // để RST của máy chủ tới trước lệnh đọc đầu tiên (cửa sổ tranh chấp của BUG-041)
        await stream.WriteAsync(new byte[16 * 1024]);
        var buffer = new MemoryStream();
        var chunk = new byte[8192];
        try
        {
            int read;
            while ((read = await stream.ReadAsync(chunk)) > 0) buffer.Write(chunk, 0, read);
        }
        catch (IOException) when (buffer.Length > 0) { }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    [Fact]
    public async Task OldClient_ConnectionAbortedBeforeAnyByte_ThrowsIOException_ReproducesBug041()
    {
        await using var server = new FakeServer(abortFirst: int.MaxValue);
        await Assert.ThrowsAnyAsync<IOException>(() => OldClientAsync(server.Port));
    }

    [Fact]
    public async Task Client_RetriesAfterEarlyAbort_ThenReturns413Response()
    {
        await using var server = new FakeServer(abortFirst: 2);
        var (text, attempts) = await OversizedUploadClient.SendAsync("127.0.0.1", server.Port, "127.0.0.1", "/x", 999_999_999);
        Assert.Equal(3, attempts.Count);
        Assert.True(attempts[0].AbortedBeforeAnyByte && attempts[1].AbortedBeforeAnyByte && !attempts[2].AbortedBeforeAnyByte);
        Assert.StartsWith("HTTP/1.1 413", text);
        Assert.Contains("vượt giới hạn dung lượng", text);
        Assert.Contains("tối đa 8 MiB", text);
        Assert.Equal(3, server.Connections);
    }

    [Fact]
    public async Task Client_ResponseThenAbort_ReturnsResponseOnFirstAttempt()
    {
        await using var server = new FakeServer(abortFirst: 0);
        var (text, attempts) = await OversizedUploadClient.SendAsync("127.0.0.1", server.Port, "127.0.0.1", "/x", 999_999_999);
        Assert.Single(attempts);
        Assert.StartsWith("HTTP/1.1 413", text);
    }

    /// <summary>Không nới ý nghĩa kiểm: máy chủ không bao giờ trả phản hồi thì test FAIL sau số lần thử tối đa.</summary>
    [Fact]
    public async Task Client_AlwaysAbortedBeforeAnyByte_Fails()
    {
        await using var server = new FakeServer(abortFirst: int.MaxValue);
        var error = await Assert.ThrowsAnyAsync<Xunit.Sdk.XunitException>(() =>
            OversizedUploadClient.SendAsync("127.0.0.1", server.Port, "127.0.0.1", "/x", 999_999_999));
        Assert.Contains($"ở cả {OversizedUploadClient.DefaultAttempts} lần gửi", error.Message);
        Assert.Equal(OversizedUploadClient.DefaultAttempts, server.Connections);
    }
}
