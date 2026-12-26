using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Tests.Http;

namespace MSA.Analyzer.Tests.DevFix067;

/// <summary>Tiện ích kiểm thử DEV-FIX-067: tiến trình ứng dụng chạy tới khi thoát, yêu cầu HTTP thô, ACE Deny tạm thời.</summary>
internal static class DevFix067Support
{
    public sealed record ProcessResult(int Exit, string Output, string Error);

    /// <summary>
    /// Chạy <c>MSA.Analyzer.Web.dll</c> của bản build test tới khi thoát (lệnh một lần hoặc khởi động lỗi), trong Job Object kill-on-close,
    /// thời hạn 2 phút. Biến môi trường ảnh hưởng môi trường/đường dẫn của host bị bỏ trước, rồi đặt <paramref name="environment"/>.
    /// </summary>
    public static async Task<ProcessResult> RunAsync(string workDirectory, IReadOnlyDictionary<string, string>? environment, params string[] args)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = workDirectory
        };
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "MSA.Analyzer.Web.dll"));
        foreach (var arg in args) info.ArgumentList.Add(arg);
        foreach (var name in new[] { "ASPNETCORE_ENVIRONMENT", "DOTNET_ENVIRONMENT", "ASPNETCORE_URLS", "ASPNETCORE_CONTENTROOT", "DOTNET_CONTENTROOT",
                     "DataProtection__KeysPath", "Logging__File__Path", "ConnectionStrings__AnalyzerDatabase", "MSA_ADMIN_PASSWORD" })
            info.Environment.Remove(name);
        foreach (var (name, value) in environment ?? new Dictionary<string, string>()) info.Environment[name] = value;
        using var job = ChildProcessJob.Create();
        using var process = Process.Start(info)!;
        job.Assign(process);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await ChildProcessInput.WriteLineAndCloseAsync(process, "");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await process.WaitForExitAsync(timeout.Token);
        return new(process.ExitCode, await output, await error);
    }

    public sealed record RawResponse(int Status, string Head, byte[] Body)
    {
        public string Text => Encoding.UTF8.GetString(Body);
        public string? Header(string name) => Head.Split("\r\n").Skip(1).Select(l => l.Split(':', 2))
            .Where(p => p.Length == 2 && p[0].Trim().Equals(name, StringComparison.OrdinalIgnoreCase)).Select(p => p[1].Trim()).FirstOrDefault();
    }

    /// <summary>Gửi yêu cầu HTTP thô (HttpClient không gửi được Host rỗng) và đọc tới khi máy chủ đóng kết nối.</summary>
    public static async Task<RawResponse> SendRawAsync(Uri baseAddress, string request)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(baseAddress.Host, baseAddress.Port);
        await using var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
        using var buffer = new MemoryStream();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await stream.CopyToAsync(buffer, timeout.Token);
        var bytes = buffer.ToArray();
        var split = IndexOf(bytes, "\r\n\r\n"u8.ToArray());
        Assert.True(split > 0, "Phản hồi không có phần đầu HTTP: " + Encoding.ASCII.GetString(bytes));
        var head = Encoding.ASCII.GetString(bytes, 0, split);
        var status = int.Parse(head.Split(' ', 3)[1], System.Globalization.CultureInfo.InvariantCulture);
        return new(status, head, bytes[(split + 4)..]);
    }

    private static int IndexOf(byte[] data, byte[] pattern)
    {
        for (var i = 0; i + pattern.Length <= data.Length; i++)
            if (data.AsSpan(i, pattern.Length).SequenceEqual(pattern)) return i;
        return -1;
    }

    /// <summary>
    /// Tạm thời thêm các ACE Deny cho chính tài khoản đang chạy test lên một thư mục (kèm cờ kế thừa/lan truyền như <c>icacls</c>:
    /// <c>(OI)(CI)</c>, <c>(OI)(IO)</c>…). Dispose gỡ đúng các ACE đó (cả bản kế thừa xuống tệp con).
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class DirectoryDeny : IDisposable
    {
        private readonly DirectoryInfo directory;
        private readonly List<FileSystemAccessRule> rules;

        public DirectoryDeny(string path, params (FileSystemRights Rights, InheritanceFlags Inheritance, PropagationFlags Propagation)[] denies)
        {
            directory = new DirectoryInfo(path);
            var user = WindowsIdentity.GetCurrent().User!;
            rules = [.. denies.Select(d => new FileSystemAccessRule(user, d.Rights, d.Inheritance, d.Propagation, AccessControlType.Deny))];
            var acl = directory.GetAccessControl();
            foreach (var rule in rules) acl.AddAccessRule(rule);
            directory.SetAccessControl(acl);
        }

        public void Dispose()
        {
            var acl = directory.GetAccessControl();
            foreach (var rule in rules) acl.RemoveAccessRuleSpecific(rule);
            directory.SetAccessControl(acl);
        }
    }
}
