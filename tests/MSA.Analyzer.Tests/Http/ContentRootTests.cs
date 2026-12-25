using System.Net;

namespace MSA.Analyzer.Tests.Http;

/// <summary>SP-07 (DEV-FIX-027A): Data Source tương đối được giải theo content root, không theo thư mục làm việc.</summary>
public sealed class ContentRootTests
{
    [Fact]
    public async Task RelativeDataSource_IsCreatedUnderContentRoot_NotWorkingDirectory()
    {
        var contentRoot = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "msa-devfix027a-root-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            await using var app = await WebAppProcess.StartAsync(["--contentRoot", contentRoot], "Data Source=du-lieu/tuong-doi.db");
            using var client = app.CreateClient();
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Studies")).StatusCode);
            Assert.True(File.Exists(Path.Combine(contentRoot, "du-lieu", "tuong-doi.db")), "CSDL phải nằm dưới content root.");
            Assert.False(Directory.Exists(Path.Combine(app.WorkDirectory, "du-lieu")), "CSDL không được tạo theo thư mục làm việc.");
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(contentRoot, true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task StartsFromForeignWorkingDirectory_UsingApplicationDirectoryAsContentRoot()
    {
        // Không truyền --contentRoot: appsettings.json phải được đọc từ thư mục ứng dụng dù thư mục làm việc là thư mục tạm.
        await using var app = await WebAppProcess.StartAsync();
        Assert.NotEqual(Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory)), Path.TrimEndingDirectorySeparator(app.WorkDirectory));
        // Dòng "Content root path" được ghi sau "Now listening on" nên có thể đến muộn hơn tín hiệu sẵn sàng.
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!app.Log.Contains("Content root path:") && DateTime.UtcNow < deadline)
            await Task.Delay(100);
        Assert.Contains($"Content root path: {Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)}", await app.WaitForLogAsync($"Content root path: {Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)}"));
    }
}
