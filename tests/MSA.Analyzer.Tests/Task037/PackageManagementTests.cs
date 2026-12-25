using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using MSA.Analyzer.Tests.Hosting;

namespace MSA.Analyzer.Tests.Task037;

/// <summary>
/// TASK-037 (ADR-006 §4.1, §4.3): Central Package Management, lock file, ở lại .NET 10 LTS và gói publish không chứa DLL công cụ thiết kế.
/// Các test đọc tệp trong repo (Directory.Packages.props, csproj, packages.lock.json, dotnet-tools.json) và gói <c>dotnet publish</c> thật.
/// </summary>
[Collection(PublishCollection.Name)]
public sealed class PackageManagementTests
{
    private static readonly string[] Projects =
    [
        @"src\MSA.Analyzer.Core\MSA.Analyzer.Core.csproj",
        @"src\MSA.Analyzer.Infrastructure\MSA.Analyzer.Infrastructure.csproj",
        @"src\MSA.Analyzer.Web\MSA.Analyzer.Web.csproj",
        @"tests\MSA.Analyzer.Tests\MSA.Analyzer.Tests.csproj",
        @"tools\MSA.Backup\MSA.Backup.csproj"
    ];

    /// <summary>Tiền tố tên DLL của công cụ thiết kế EF Core (ADR-006 §4.3) không được có trong gói publish.</summary>
    private static readonly string[] DesignTimePrefixes =
        ["Microsoft.CodeAnalysis", "Mono.TextTemplating", "Humanizer", "Microsoft.EntityFrameworkCore.Design", "Microsoft.Build"];

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "MSA.StatisticalAnalyzer.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Không tìm thấy thư mục gốc của solution.");
    }

    private static string FullPath(string relative) => Path.Combine(RepositoryRoot(), relative.Replace('\\', Path.DirectorySeparatorChar));

    private static Dictionary<string, string> CentralVersions()
    {
        var props = XDocument.Load(FullPath("Directory.Packages.props"));
        return props.Descendants("PackageVersion").ToDictionary(x => (string)x.Attribute("Include")!, x => (string)x.Attribute("Version")!,
            StringComparer.OrdinalIgnoreCase);
    }

    private static Dictionary<string, (string Type, string Resolved)> LockFile(string project)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(FullPath(project))!, "packages.lock.json")));
        var framework = json.RootElement.GetProperty("dependencies").GetProperty("net10.0");
        return framework.EnumerateObject().ToDictionary(p => p.Name,
            p => (p.Value.GetProperty("type").GetString()!, p.Value.TryGetProperty("resolved", out var r) ? r.GetString()! : ""), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void DirectoryPackagesProps_EnablesCentralVersionsAndLockedReleaseRestore()
    {
        var props = XDocument.Load(FullPath("Directory.Packages.props"));
        string? Property(string name) => props.Descendants(name).SingleOrDefault()?.Value;
        Assert.Equal("true", Property("ManagePackageVersionsCentrally"));
        Assert.Equal("true", Property("RestorePackagesWithLockFile"));
        var locked = props.Descendants("RestoreLockedMode").Single();
        Assert.Equal("true", locked.Value);
        Assert.Equal("'$(Configuration)' == 'Release'", (string?)locked.Attribute("Condition"));
        Assert.All(props.Descendants("PackageVersion"), x => Assert.False(string.IsNullOrWhiteSpace((string?)x.Attribute("Version"))));
    }

    [Fact]
    public void EveryProject_ReferencesPackagesWithoutVersion_AndLockFileMatchesCentralVersion()
    {
        var central = CentralVersions();
        foreach (var project in Projects)
        {
            var references = XDocument.Load(FullPath(project)).Descendants("PackageReference").ToArray();
            Assert.NotEmpty(references);
            var locked = LockFile(project);
            foreach (var reference in references)
            {
                var name = (string)reference.Attribute("Include")!;
                Assert.True(reference.Attribute("Version") is null && reference.Element("Version") is null,
                    $"{project}: {name} không được ghi Version trong csproj (CPM).");
                Assert.True(central.TryGetValue(name, out var version), $"{project}: {name} thiếu PackageVersion trong Directory.Packages.props.");
                Assert.True(locked.TryGetValue(name, out var entry), $"{project}: packages.lock.json thiếu {name}.");
                Assert.Equal(("Direct", version), entry);
            }
        }
    }

    [Fact]
    public void StaysOnDotNet10Lts_EfCoreSqliteAndPkcsOnPatchLine10_0()
    {
        // ADR-006 §4.1 (PO-P1): không lên EF Core 11/.NET 11, không ép SQLitePCLRaw 3.x.
        var central = CentralVersions();
        foreach (var name in new[] { "Microsoft.EntityFrameworkCore.Sqlite", "Microsoft.EntityFrameworkCore.Design", "Microsoft.Data.Sqlite",
                     "Microsoft.AspNetCore.Identity.EntityFrameworkCore", "System.Security.Cryptography.Pkcs" })
            Assert.StartsWith("10.0.", central[name], StringComparison.Ordinal);
        Assert.DoesNotContain(central.Keys, k => k.StartsWith("SQLitePCLRaw", StringComparison.OrdinalIgnoreCase));
        foreach (var project in Projects)
            foreach (var (name, (_, resolved)) in LockFile(project))
            {
                if (name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("Microsoft.Data.Sqlite", StringComparison.OrdinalIgnoreCase))
                    Assert.StartsWith("10.0.", resolved, StringComparison.Ordinal);
                if (name.StartsWith("SQLitePCLRaw", StringComparison.OrdinalIgnoreCase))
                    Assert.StartsWith("2.1.", resolved, StringComparison.Ordinal);
            }

        // Công cụ dotnet-ef cùng phiên bản với EF Core của ứng dụng.
        using var tools = JsonDocument.Parse(File.ReadAllText(FullPath("dotnet-tools.json")));
        Assert.Equal(central["Microsoft.EntityFrameworkCore.Design"],
            tools.RootElement.GetProperty("tools").GetProperty("dotnet-ef").GetProperty("version").GetString());
    }

    [Fact]
    public void EfCoreDesign_IsPrivateAssetsAll()
    {
        foreach (var project in new[] { Projects[1], Projects[2] })
        {
            var design = XDocument.Load(FullPath(project)).Descendants("PackageReference")
                .Single(x => (string?)x.Attribute("Include") == "Microsoft.EntityFrameworkCore.Design");
            Assert.Equal("all", design.Element("PrivateAssets")?.Value);
        }
    }

    /// <summary>
    /// TASK-037 (nhóm #4): PDFsharp/MigraDoc 6.5.x đổi giấy phép MIT sang AGPL-3.0-only và kiểm giấy phép lúc chạy
    /// (<c>PdfSharpLicenseException</c> khi tạo PdfDocument). Giữ dòng 6.2.x (MIT) cho tới khi có quyết định về giấy phép.
    /// </summary>
    [Fact]
    public void PdfSharp_StaysOnMitLicensedLine6_2()
    {
        Assert.StartsWith("6.2.", CentralVersions()["PDFsharp-MigraDoc"], StringComparison.Ordinal);
        foreach (var project in new[] { Projects[2], Projects[3] })
            foreach (var (name, (_, resolved)) in LockFile(project))
                if (name.StartsWith("PDFsharp", StringComparison.OrdinalIgnoreCase))
                    Assert.StartsWith("6.2.", resolved, StringComparison.Ordinal);
    }

    /// <summary>ADR-006 §4.3, §9.7: gói publish Release không chứa DLL công cụ thiết kế (Roslyn, Mono.TextTemplating, Humanizer...).</summary>
    [Fact]
    public async Task ReleasePublish_ContainsNoDesignTimeAssemblies()
    {
        var output = TestTempDirectories.Create("msa-publish-");
        try
        {
            var info = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var arg in new[] { "publish", FullPath(Projects[2]), "-c", "Release", "--no-build", "--nologo", "-o",
                         Path.Combine(output, "app"), "-nodeReuse:false", "--disable-build-servers" })
                info.ArgumentList.Add(arg);
            info.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            info.Environment["MSBUILDNODEHANDSHAKESALT"] = "msa-task037-" + Guid.NewGuid().ToString("N");
            var result = await PublishPackageTests.RunAsync(info, PublishPackageTests.PublishTimeout);
            Assert.True(result.ExitCode == 0, $"dotnet publish thoát với mã {result.ExitCode}.\n{result.Output}");

            var files = Directory.GetFiles(Path.Combine(output, "app"), "*.dll", SearchOption.AllDirectories).Select(Path.GetFileName).ToArray();
            Assert.Contains("MSA.Analyzer.Web.dll", files);
            Assert.Contains("Microsoft.EntityFrameworkCore.Sqlite.dll", files);
            foreach (var prefix in DesignTimePrefixes)
                Assert.DoesNotContain(files, f => f!.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            var deps = File.ReadAllText(Path.Combine(output, "app", "MSA.Analyzer.Web.deps.json"));
            foreach (var prefix in DesignTimePrefixes)
                Assert.DoesNotContain("\"" + prefix, deps, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            TestTempDirectories.TryDelete(output);
        }
    }
}
