using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Tests.Hosting;
using MSA.Backup;

namespace MSA.Analyzer.Tests.Task040;

/// <summary>
/// TASK-040 AC-5 (ADR-003 §4.5.10 mục 3, rủi ro R5): <b>một bảng ca dùng chung</b> chạy với cả ứng dụng (<see cref="SqliteInstanceMarker"/>, cảnh báo)
/// và công cụ (<see cref="SqliteBackupTool.RunningInstance"/>, từ chối khôi phục), trên tiến trình thật của máy này.
/// Phần giao cho kết luận nhất quán; ba khác biệt có chủ đích được khẳng định tường minh. Sửa quy tắc ở một bên thì phải sửa bảng này.
/// </summary>
public sealed class SharedLivenessTableTests
{
    /// <summary>Một ca: cách dựng tệp dấu vết, ứng dụng có cảnh báo không, công cụ có từ chối không, và đây có phải khác biệt có chủ đích.</summary>
    public sealed record Case(string Name, bool AppWarns, bool ToolRefuses, string Note)
    {
        public bool Intentional => AppWarns != ToolRefuses;
        public override string ToString() => Name;
    }

    public static readonly IReadOnlyList<Case> Table =
    [
        // Phần giao: hai bên phải giống nhau.
        new("cung-may-pid-song", true, true, "PID sống, khởi động trước started + 5 s, updated 20 s"),
        new("cung-may-pid-chet", false, false, "PID đã thoát"),
        new("cung-may-pid-dung-lai", false, false, "PID sống nhưng khởi động sau started + 5 s"),
        new("cung-may-khong-doc-duoc", true, true, "tiến trình hệ thống (lsass): không đọc được hoặc khởi động trước started → còn sống"),
        new("stopped", false, false, "có dòng stopped="),
        new("khac-may-30s", true, true, "máy khác, updated 30 s"),
        new("khac-may-150s", false, false, "máy khác, updated 150 s"),
        // Ba khác biệt có chủ đích (mục 2.2).
        new("cung-may-pid-song-updated-90s", false, true, "khác biệt 1: ứng dụng đòi updated ≤ 60 s, công cụ thì không (tiến trình treo)"),
        new("khac-may-90s", false, true, "khác biệt 2: máy khác 60 s / 120 s"),
        new("tep-hong", false, true, "khác biệt 3: ứng dụng bỏ qua và ghi đè, công cụ từ chối")
    ];

    public static TheoryData<string> CaseNames()
    {
        var data = new TheoryData<string>();
        foreach (var c in Table) data.Add(c.Name);
        return data;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static string Marker(int pid, string machine, DateTimeOffset started, DateTimeOffset updated, bool stopped = false) =>
        string.Create(CultureInfo.InvariantCulture, $"pid={pid}\nmachine={machine}\nstarted={started:o}\nupdated={updated:o}\n") +
        (stopped ? string.Create(CultureInfo.InvariantCulture, $"stopped={updated:o}\n") : "");

    private static DateTimeOffset StartOf(Process process) => new(process.StartTime.ToUniversalTime(), TimeSpan.Zero);

    [Fact]
    public void Table_HasExactlyThreeIntentionalDifferences()
    {
        Assert.Equal(["cung-may-pid-song-updated-90s", "khac-may-90s", "tep-hong"], Table.Where(c => c.Intentional).Select(c => c.Name));
        Assert.Equal(Table.Count, Table.Select(c => c.Name).Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void SameCase_AppAndTool_AgreeExceptIntentionalDifferences(string name)
    {
        var expected = Table.Single(c => c.Name == name);
        var directory = Directory.CreateTempSubdirectory("msa-t040-table-");
        using var live = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c ping -n 60 127.0.0.1 >nul") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            var now = DateTimeOffset.UtcNow;
            var host = Environment.MachineName;
            var liveStart = StartOf(live);
            int deadPid;
            using (var finished = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c exit 0") { CreateNoWindow = true, UseShellExecute = false })!)
            {
                finished.WaitForExit();
                deadPid = finished.Id;
            }
            var system = Process.GetProcessesByName("lsass").First();
            var text = name switch
            {
                "cung-may-pid-song" => Marker(live.Id, host, liveStart.AddSeconds(1), now.AddSeconds(-20)),
                "cung-may-pid-chet" => Marker(deadPid, host, now.AddMinutes(-1), now.AddSeconds(-20)),
                "cung-may-pid-dung-lai" => Marker(live.Id, host, liveStart.AddHours(-1), now.AddSeconds(-20)),
                "cung-may-khong-doc-duoc" => Marker(system.Id, host, now, now.AddSeconds(-20)),
                "stopped" => Marker(live.Id, host, liveStart.AddSeconds(1), now.AddSeconds(-20), stopped: true),
                "khac-may-30s" => Marker(4242, "MAY-KHAC", now.AddDays(-1), now.AddSeconds(-30)),
                "khac-may-150s" => Marker(4242, "MAY-KHAC", now.AddDays(-1), now.AddSeconds(-150)),
                "cung-may-pid-song-updated-90s" => Marker(live.Id, host, liveStart.AddSeconds(1), now.AddSeconds(-90)),
                "khac-may-90s" => Marker(4242, "MAY-KHAC", now.AddDays(-1), now.AddSeconds(-90)),
                "tep-hong" => "rác\n",
                _ => throw new ArgumentOutOfRangeException(nameof(name))
            };
            var database = Path.Combine(directory.FullName, "msa-analyzer.db");
            var markerPath = SqliteBackupTool.InstanceMarkerPath(database);
            File.WriteAllText(markerPath, text, new UTF8Encoding(false));

            // Công cụ đọc trước (ứng dụng sẽ ghi đè tệp).
            var refusal = SqliteBackupTool.RunningInstance(database, new FixedTime(now));
            Assert.Equal(expected.ToolRefuses, refusal is not null);

            var logger = new ListLogger<SqliteInstanceMarker>();
            using (var marker = SqliteInstanceMarker.Start($"Data Source={database}", logger, new ManualTimeProvider(now), TimeSpan.FromHours(1))!)
            {
                Assert.Equal(expected.AppWarns ? 1 : 0, marker.Warnings);
                Assert.Equal(expected.AppWarns ? 1 : 0, logger.Entries.Count(e => e.Level == LogLevel.Warning));
                // Ứng dụng không bao giờ dừng vì tệp phụ và luôn ghi đè bằng dấu vết của mình.
                Assert.Contains($"pid={Environment.ProcessId}\n", File.ReadAllText(markerPath));
            }
        }
        finally
        {
            if (!live.HasExited) live.Kill(true);
            live.WaitForExit();
            directory.Delete(true);
        }
    }
}
