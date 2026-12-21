using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Tests.Hosting;

namespace MSA.Analyzer.Tests.Task040;

/// <summary>
/// TASK-040 (ADR-003 §4.5.10): quy tắc "còn sống" của <see cref="SqliteInstanceMarker"/> theo <c>MSA.Backup</c> (L1, AC-3),
/// tệp dấu vết hỏng không làm lỗi khởi động hay dừng tiến trình (L3, AC-4), không ghi được tệp thì log Warning có giới hạn tần suất (L4, AC-6).
/// </summary>
public sealed class InstanceMarkerHardeningTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 3, 0, 0, TimeSpan.Zero);

    private static string Connection(DirectoryInfo directory) => $"Data Source={Path.Combine(directory.FullName, "data.db")}";

    private static string MarkerFile(DirectoryInfo directory) => Path.Combine(directory.FullName, "data.instance");

    private static string Marker(int pid, string machine, DateTimeOffset started, DateTimeOffset updated) =>
        string.Create(CultureInfo.InvariantCulture, $"pid={pid}\nmachine={machine}\nstarted={started:o}\nupdated={updated:o}\n");

    /// <summary>Tiến trình giả: mỗi thuộc tính có thể trả giá trị hoặc ném ngoại lệ như <see cref="Process"/>.</summary>
    private sealed class FakeProcess(Func<bool> hasExited, Func<DateTime> startTime) : SqliteInstanceMarker.IProcessView
    {
        public bool HasExited => hasExited();
        public DateTime StartTime => startTime();
        public void Dispose() { }
    }

    private static Func<int, SqliteInstanceMarker.IProcessView> Probe(string kind, DateTimeOffset markerStarted) => kind switch
    {
        "khong-ton-tai" => _ => throw new ArgumentException("Process with an Id of 4242 is not running."),
        "da-thoat" => _ => new FakeProcess(() => true, () => throw new InvalidOperationException("exited")),
        "win32-hasexited" => _ => new FakeProcess(() => throw new Win32Exception(5, "Access is denied."), () => markerStarted.UtcDateTime),
        "win32-starttime" => _ => new FakeProcess(() => false, () => throw new Win32Exception(5, "Access is denied.")),
        "khoi-dong-sau" => _ => new FakeProcess(() => false, () => markerStarted.UtcDateTime.AddSeconds(6)),
        "khoi-dong-truoc" => _ => new FakeProcess(() => false, () => markerStarted.UtcDateTime.AddMinutes(-1)),
        "khoi-dong-bien-5s" => _ => new FakeProcess(() => false, () => markerStarted.UtcDateTime.AddSeconds(5)),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    // ---------- AC-3 (L1) ----------

    /// <summary>
    /// AC-3: mỗi nhánh của quy tắc còn sống, qua điểm thay thế nội bộ (không cần tài khoản thật). <c>Win32Exception</c> (khác tài khoản) →
    /// <b>cảnh báo</b> (trước TASK-040: coi là đã chết, không cảnh báo).
    /// </summary>
    [Theory]
    [InlineData("khong-ton-tai", false)]
    [InlineData("da-thoat", false)]
    [InlineData("win32-hasexited", true)]
    [InlineData("win32-starttime", true)]
    [InlineData("khoi-dong-sau", false)]
    [InlineData("khoi-dong-truoc", true)]
    [InlineData("khoi-dong-bien-5s", true)]
    public void Liveness_SameMachine_FollowsBackupToolRule(string kind, bool warns)
    {
        var directory = Directory.CreateTempSubdirectory("msa-t040-");
        try
        {
            var otherPid = Environment.ProcessId + 1;
            var started = Now.AddMinutes(-5);
            File.WriteAllText(MarkerFile(directory), Marker(otherPid, Environment.MachineName, started, Now.AddSeconds(-20)));
            var logger = new ListLogger<SqliteInstanceMarker>();
            using var marker = SqliteInstanceMarker.Start(Connection(directory), logger, new ManualTimeProvider(Now), TimeSpan.FromHours(1),
                Probe(kind, started))!;
            Assert.Equal(warns ? 1 : 0, marker.Warnings);
            Assert.Equal(warns ? 1 : 0, logger.Entries.Count(e => e.Level == LogLevel.Warning && e.Message.Contains(SqliteInstanceMarker.WarningMessage)));
            Assert.Contains($"pid={Environment.ProcessId}\n", File.ReadAllText(MarkerFile(directory)));
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("khong-ton-tai", false)]
    [InlineData("da-thoat", false)]
    [InlineData("win32-hasexited", true)]
    [InlineData("win32-starttime", true)]
    [InlineData("khoi-dong-sau", false)]
    [InlineData("khoi-dong-truoc", true)]
    public void IsAlive_EachBranch(string kind, bool alive)
    {
        var started = Now.AddMinutes(-5);
        Assert.Equal(alive, SqliteInstanceMarker.IsAlive(4242, started, Probe(kind, started)));
    }

    /// <summary>Máy khác: không hỏi tiến trình (PID thuộc máy khác), chỉ theo độ mới ≤ 60 s.</summary>
    [Fact]
    public void Liveness_OtherMachine_DoesNotProbeProcess()
    {
        var directory = Directory.CreateTempSubdirectory("msa-t040-");
        try
        {
            File.WriteAllText(MarkerFile(directory), Marker(4242, "MAY-KHAC", Now.AddHours(-1), Now.AddSeconds(-20)));
            using var marker = SqliteInstanceMarker.Start(Connection(directory), new ListLogger<SqliteInstanceMarker>(), new ManualTimeProvider(Now),
                TimeSpan.FromHours(1), _ => throw new InvalidOperationException("Không được hỏi tiến trình của máy khác"))!;
            Assert.Equal(1, marker.Warnings);
        }
        finally { directory.Delete(true); }
    }

    // ---------- AC-4 (L3) ----------

    public static TheoryData<string, byte[]> BrokenMarkers()
    {
        var live = Environment.ProcessId + 1;
        var started = Now.AddMinutes(-5).ToString("o", CultureInfo.InvariantCulture);
        var updated = Now.AddSeconds(-10).ToString("o", CultureInfo.InvariantCulture);
        return new()
        {
            { "pid-hai-lan", Encoding.UTF8.GetBytes($"pid=abc\npid={live}\nmachine=MAY-KHAC\nstarted={started}\nupdated={updated}\n") },
            { "pid-va-PID", Encoding.UTF8.GetBytes($"pid=abc\nPID={live}\nmachine=MAY-KHAC\nstarted={started}\nupdated={updated}\n") },
            { "nhi-phan", [0x00, 0xFF, 0xFE, 0x3D, 0x3D, 0x0A, 0xC3, 0x28, 0x70, 0x69, 0x64, 0x3D, 0x0A, 0x80, 0x81] },
            { "rong", [] },
            { "chi-stopped", Encoding.UTF8.GetBytes($"stopped={updated}\n") },
            { "khong-co-started", Encoding.UTF8.GetBytes($"pid={live}\nmachine={Environment.MachineName}\nupdated={updated}\n") },
            { "crlf", Encoding.UTF8.GetBytes($"pid={live}\r\nmachine=MAY-KHAC\r\nstarted={started}\r\nupdated={updated}\r\n") }
        };
    }

    /// <summary>
    /// AC-4: tệp <c>.instance</c> có khóa trùng, nhị phân, rỗng, chỉ có <c>stopped=</c>, thiếu <c>started</c>: khởi động không lỗi, nhiều nhịp không ném,
    /// tệp chứa dấu vết của chính tiến trình. Trước TASK-040, "pid-hai-lan" và "pid-va-PID" làm <c>Start</c> ném <see cref="ArgumentException"/>
    /// (đã tái hiện; ứng dụng dừng khi khởi động với cổng ghi bật). Khóa trùng: dòng cuối thắng (như <c>MSA.Backup</c>) → máy khác, mới → cảnh báo.
    /// </summary>
    [Theory]
    [MemberData(nameof(BrokenMarkers))]
    public void BrokenMarker_NeverThrows_AndIsOverwrittenWithOwnTrace(string kind, byte[] content)
    {
        var directory = Directory.CreateTempSubdirectory("msa-t040-");
        try
        {
            File.WriteAllBytes(MarkerFile(directory), content);
            var time = new ManualTimeProvider(Now);
            var logger = new ListLogger<SqliteInstanceMarker>();
            using var marker = SqliteInstanceMarker.Start(Connection(directory), logger, time, TimeSpan.FromHours(1))!;
            for (var i = 0; i < 3; i++)
            {
                time.Advance(TimeSpan.FromSeconds(30));
                marker.Beat();
            }
            var text = File.ReadAllText(MarkerFile(directory));
            Assert.Contains($"pid={Environment.ProcessId}\n", text);
            Assert.Contains($"machine={Environment.MachineName}\n", text);
            var expectedWarnings = kind is "pid-hai-lan" or "pid-va-PID" or "crlf" ? 1 : 0;
            Assert.Equal(expectedWarnings, marker.Warnings);
            Assert.Equal(0, marker.WriteFailureWarnings);
        }
        finally { directory.Delete(true); }
    }

    /// <summary>AC-4: tệp bị khóa <c>FileShare.None</c> → khởi động và các nhịp không ném; mở khóa xong, nhịp kế tiếp ghi dấu vết của chính tiến trình.</summary>
    [Fact]
    public void LockedMarker_NeverThrows_ThenRecoversOnNextBeat()
    {
        var directory = Directory.CreateTempSubdirectory("msa-t040-");
        try
        {
            File.WriteAllText(MarkerFile(directory), Marker(4242, "MAY-KHAC", Now.AddHours(-1), Now.AddSeconds(-5)));
            var time = new ManualTimeProvider(Now);
            var logger = new ListLogger<SqliteInstanceMarker>();
            SqliteInstanceMarker marker;
            using (new FileStream(MarkerFile(directory), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                marker = SqliteInstanceMarker.Start(Connection(directory), logger, time, TimeSpan.FromHours(1))!;
                time.Advance(TimeSpan.FromSeconds(30));
                marker.Beat();
                time.Advance(TimeSpan.FromSeconds(30));
                marker.Beat();
                Assert.Equal(1, marker.WriteFailureWarnings); // L4: không ghi được → Warning, không lặp trong 10 phút
            }
            using (marker)
            {
                time.Advance(TimeSpan.FromSeconds(30));
                marker.Beat();
                Assert.Contains($"pid={Environment.ProcessId}\n", File.ReadAllText(MarkerFile(directory)));
            }
            Assert.Contains("stopped=", File.ReadAllText(MarkerFile(directory)));
        }
        finally { directory.Delete(true); }
    }

    /// <summary>L3: Dispose không ném khi tệp bị khóa hoặc đã bị thay bằng thư mục.</summary>
    [Fact]
    public void Dispose_NeverThrows_WhenMarkerUnavailable()
    {
        var directory = Directory.CreateTempSubdirectory("msa-t040-");
        try
        {
            var marker = SqliteInstanceMarker.Start(Connection(directory), new ListLogger<SqliteInstanceMarker>(), new ManualTimeProvider(Now),
                TimeSpan.FromHours(1))!;
            using (new FileStream(MarkerFile(directory), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                marker.Dispose();
            marker.Dispose();
        }
        finally { directory.Delete(true); }
    }

    // ---------- AC-6 (L4) ----------

    /// <summary>
    /// AC-6: không ghi được tệp <c>.instance</c> (ở đây: đường dẫn bị một thư mục chiếm) → đúng 1 Warning khi khởi động, thông điệp nêu hệ quả với
    /// <c>restore</c>; không lặp trong 10 phút (thời gian giả); sau 10 phút lặp lại 1 lần. Trước TASK-040 chỉ log Debug.
    /// </summary>
    [Fact]
    public void WriteFailure_LogsOneWarningAtStartup_ThenAtMostOncePerTenMinutes()
    {
        var directory = Directory.CreateTempSubdirectory("msa-t040-");
        try
        {
            Directory.CreateDirectory(MarkerFile(directory));
            var time = new ManualTimeProvider(Now);
            var logger = new ListLogger<SqliteInstanceMarker>();
            using var marker = SqliteInstanceMarker.Start(Connection(directory), logger, time, TimeSpan.FromHours(1))!;
            var warning = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
            Assert.StartsWith(SqliteInstanceMarker.WriteFailureMessage + " " + marker.MarkerPath + ":", warning.Message);
            Assert.Contains("MSA.Backup restore sẽ không nhận biết được ứng dụng đang chạy khi nhàn rỗi", warning.Message);
            Assert.Contains("cảnh báo nhiều tiến trình không hoạt động", warning.Message);
            for (var i = 0; i < 19; i++)
            {
                time.Advance(TimeSpan.FromSeconds(30)); // tới 9 phút 30 giây
                marker.Beat();
            }
            Assert.Equal(1, marker.WriteFailureWarnings);
            time.Advance(TimeSpan.FromSeconds(30)); // đúng 10 phút
            marker.Beat();
            Assert.Equal(2, marker.WriteFailureWarnings);
            Assert.Equal(2, logger.Entries.Count(e => e.Level == LogLevel.Warning));
            Assert.Equal(0, marker.Warnings);
        }
        finally { directory.Delete(true); }
    }
}
