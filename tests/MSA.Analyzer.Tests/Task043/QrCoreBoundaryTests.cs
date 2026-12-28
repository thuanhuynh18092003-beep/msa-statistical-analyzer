using System.Security.Cryptography;
using System.Text.RegularExpressions;
using MSA.Analyzer.Core.Qr;
using MSA.Analyzer.Core.Security;

namespace MSA.Analyzer.Tests.Task043;

/// <summary>
/// TASK-043 AC-QR-04 (ADR-007 §26.2): Core không tham chiếu Infrastructure/Web/EF/ASP.NET/thư viện QR; mã QR trong Core không có I/O,
/// đồng hồ, ngẫu nhiên hay mạng. Quyền mới <c>qr.revoke</c> chỉ thuộc Approver, chưa có handler (SPEC-QR-PRINT v1.1 §2).
/// Dữ liệu chuẩn trong <c>Task043/Fixtures</c> trùng byte với bản của QC (khi thư mục QC có trên máy).
/// </summary>
public sealed class QrCoreBoundaryTests
{
    private static string RepoRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MSA.StatisticalAnalyzer.slnx"))) root = root.Parent;
        return root?.FullName ?? throw new InvalidOperationException("Không tìm thấy thư mục gốc repo.");
    }

    [Fact]
    public void CoreAssembly_ReferencesNoInfrastructureWebEfAspNetOrQrLibrary()
    {
        var references = typeof(QrEligibilityService).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToArray();
        Assert.All(references, name => Assert.True(name.StartsWith("System", StringComparison.Ordinal) || name == "MathNet.Numerics" ||
            name == "netstandard" || name == "mscorlib", $"Core tham chiếu {name}"));
        Assert.DoesNotContain(references, n => n.Contains("EntityFramework", StringComparison.Ordinal) || n.Contains("AspNetCore", StringComparison.Ordinal)
            || n.StartsWith("MSA.Analyzer.Infrastructure", StringComparison.Ordinal) || n.StartsWith("MSA.Analyzer.Web", StringComparison.Ordinal)
            || n.Contains("QrCodeGenerator", StringComparison.Ordinal) || n.StartsWith("Microsoft.Extensions", StringComparison.Ordinal));
        var csproj = File.ReadAllText(Path.Combine(RepoRoot(), "src", "MSA.Analyzer.Core", "MSA.Analyzer.Core.csproj"));
        Assert.DoesNotContain("ProjectReference", csproj, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(csproj, "PackageReference")); // chỉ MathNet.Numerics
    }

    [Fact]
    public void QrCoreSource_HasNoIoClockRandomOrNetwork()
    {
        var files = Directory.GetFiles(Path.Combine(RepoRoot(), "src", "MSA.Analyzer.Core", "Qr"), "*.cs");
        Assert.Equal(5, files.Length);
        string[] forbidden = ["File.", "Directory.", "FileStream", "HttpClient", "Socket", "WebRequest", "Dns.", "DateTime.", "DateTimeOffset.",
            "TimeProvider", "Stopwatch", "Random", "Environment.", "Console.", "Thread.", "Task.", "async ", "Interlocked", "static volatile"];
        foreach (var file in files)
        {
            var source = File.ReadAllText(file);
            foreach (var token in forbidden)
                Assert.False(source.Contains(token, StringComparison.Ordinal), $"{Path.GetFileName(file)} chứa '{token}'");
        }
    }

    [Fact]
    public void QrRevoke_IsApproverOnly_AndListed()
    {
        Assert.Equal("qr.revoke", Permissions.QrRevoke);
        Assert.Contains(Permissions.QrRevoke, Permissions.All);
        Assert.Equal([Roles.Approver], RolePermissions.RolesWith(Permissions.QrRevoke));
        Assert.False(Permissions.IsPseudo(Permissions.QrRevoke));
        // Quyền có sẵn của QR không đổi (SPEC §2): qr.print cho MsaEngineer và Approver; result.approve chỉ Approver.
        Assert.Equal([Roles.MsaEngineer, Roles.Approver], RolePermissions.RolesWith(Permissions.QrPrint));
        Assert.Equal([Roles.Approver], RolePermissions.RolesWith(Permissions.ResultApprove));
    }

    [Fact]
    public void QrRevoke_IsUsedOnlyByResultsPage()
    {
        var web = Path.Combine(RepoRoot(), "src", "MSA.Analyzer.Web");
        var uses = Directory.GetFiles(web, "*.cs*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("Permissions.QrRevoke", StringComparison.Ordinal))
            .Select(Path.GetFileName);
        Assert.Equal(["Results.cshtml.cs"], uses); // TASK-046
    }

    [Fact]
    public void Fixtures_AreByteIdenticalToQcReferenceData_WhenAvailable()
    {
        var local = Directory.GetFiles(QrFixtures.Directory).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(18, local.Length); // 17 CSV + expected_results.json
        var qc = @"D:\thuancoder\Report_progress_QC\Statistical_Validation\QR-PASS-CRITERIA";
        if (!Directory.Exists(qc)) return; // máy khác: chỉ kiểm số tệp; bằng chứng trùng byte nằm trong báo cáo
        foreach (var name in local)
            Assert.Equal(SHA256.HashData(File.ReadAllBytes(Path.Combine(qc, name!))), SHA256.HashData(File.ReadAllBytes(Path.Combine(QrFixtures.Directory, name!))));
    }
}
