using System.Diagnostics;

namespace MSA.Analyzer.Tests.Hosting;

/// <summary>SP-14 (DEV-FIX-027A): gói publish Release không chứa appsettings.Development.json và tệp .pdb.</summary>
public sealed class PublishPackageTests
{
    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "MSA.StatisticalAnalyzer.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Không tìm thấy thư mục gốc của solution.");
    }

    [Fact]
    public async Task ReleasePublish_ExcludesDevelopmentSettingsAndSymbols()
    {
        var output = Path.Combine(Path.GetTempPath(), "msa-devfix027a-publish-" + Guid.NewGuid().ToString("N"));
        try
        {
            var project = Path.Combine(RepositoryRoot(), "src", "MSA.Analyzer.Web", "MSA.Analyzer.Web.csproj");
            var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            // --no-build: dùng bản build Release vừa tạo (dự án test đã tham chiếu dự án Web), không ghi lại obj/bin.
            foreach (var arg in new[] { "publish", project, "-c", "Release", "--no-build", "--nologo", "-o", output }) info.ArgumentList.Add(arg);
            using var process = Process.Start(info)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, await stdout + await stderr);

            var files = Directory.GetFiles(output, "*", SearchOption.AllDirectories).Select(Path.GetFileName).ToArray();
            Assert.Contains("MSA.Analyzer.Web.dll", files);
            Assert.Contains("appsettings.json", files);
            Assert.Contains("appsettings.Production.json", files);
            Assert.DoesNotContain("appsettings.Development.json", files);
            Assert.DoesNotContain(files, f => f!.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (Directory.Exists(output)) Directory.Delete(output, true);
        }
    }
}
