using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.RegularExpressions;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Tests.Http;

namespace MSA.Analyzer.Tests.Task032;

/// <summary>Tiện ích kiểm thử TASK-032 (thư mục tạm, chứng chỉ thử, quyền NTFS tạm thời, form HTTP).</summary>
internal static partial class Task032Support
{
    /// <summary>Thư mục tạm có đánh dấu chủ sở hữu (dọn ở lần chạy sau nếu tiến trình test chết).</summary>
    public sealed class TempDir : IDisposable
    {
        public string Path { get; } = TestTempDirectories.Create("msa-task032-");
        public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);
        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            TestTempDirectories.TryDelete(Path);
        }
    }

    /// <summary>Chứng chỉ tự ký cho Kestrel HTTPS trong test (SAN: localhost, msa.test, 127.0.0.1), lưu PFX có mật khẩu.</summary>
    public static (string PfxPath, string Password, string Thumbprint) CreateTestCertificate(string directory)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=msa.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddDnsName("msa.test");
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(7));
        var password = Guid.NewGuid().ToString("N");
        var path = System.IO.Path.Combine(directory, "test-cert.pfx");
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx, password));
        return (path, password, certificate.Thumbprint);
    }

    public static HttpClient HttpsClient(Uri baseAddress, string thumbprint, CookieContainer? cookies = null) => new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = cookies is not null, CookieContainer = cookies ?? new CookieContainer(),
        ServerCertificateCustomValidationCallback = (_, certificate, _, _) => certificate?.Thumbprint == thumbprint
    })
    { BaseAddress = baseAddress, Timeout = TimeSpan.FromMinutes(1) };

    [GeneratedRegex(@"Now listening on: (https://127\.0\.0\.1:\d+)")]
    private static partial Regex HttpsListening();

    public static Uri HttpsAddress(WebAppProcess app) =>
        HttpsListening().Match(app.Log) is { Success: true } m ? new Uri(m.Groups[1].Value) : throw new InvalidOperationException("Không thấy cổng HTTPS:\n" + app.Log);

    public static int FreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>Tạm thời từ chối một quyền NTFS của người dùng hiện tại trên tệp/thư mục; dispose thì gỡ đúng mục từ chối đó.</summary>
    public sealed class DenyAccess : IDisposable
    {
        private readonly FileSystemInfo target;
        private readonly FileSystemAccessRule rule;

        public DenyAccess(FileSystemInfo target, FileSystemRights rights)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            this.target = target;
            var inheritance = target is DirectoryInfo ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit : InheritanceFlags.None;
            rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, rights, inheritance, PropagationFlags.None, AccessControlType.Deny);
            Change(add: true);
        }

        private void Change(bool add)
        {
            if (!OperatingSystem.IsWindows()) return;
            switch (target)
            {
                case DirectoryInfo directory:
                    var dirAcl = directory.GetAccessControl();
                    if (add) dirAcl.AddAccessRule(rule); else dirAcl.RemoveAccessRuleSpecific(rule);
                    directory.SetAccessControl(dirAcl);
                    break;
                case FileInfo file:
                    var fileAcl = file.GetAccessControl();
                    if (add) fileAcl.AddAccessRule(rule); else fileAcl.RemoveAccessRuleSpecific(rule);
                    file.SetAccessControl(fileAcl);
                    break;
            }
        }

        public void Dispose() => Change(add: false);
    }

    public static Dictionary<string, string> StudyForm(string antiforgery, string processName) => new()
    {
        ["__RequestVerificationToken"] = antiforgery, ["Input.ModelCode"] = "T032", ["Input.ProcessCode"] = "DP", ["Input.ProcessName"] = processName,
        ["Input.Type"] = "Grr", ["Input.Description"] = "TASK-032", ["Input.NumberOfParts"] = "2", ["Input.NumberOfAppraisers"] = "2",
        ["Input.NumberOfTrials"] = "2", ["Input.MeasurementUnit"] = "mm", ["Input.AnalysisMethod"] = AnalysisMethodCatalog.BalancedCrossedAnova,
        ["Input.LowerSpecificationLimit"] = "", ["Input.UpperSpecificationLimit"] = ""
    };
}
