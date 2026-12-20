using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MSA.Analyzer.Infrastructure.Data.WriteGate;

/// <summary>
/// ADR-003 §4.5.7(2): dấu vết tiến trình dùng CSDL. Ghi tệp <c>&lt;tên CSDL&gt;.instance</c> cạnh tệp CSDL (mặc định trong <c>App_Data</c>)
/// gồm PID, thời điểm khởi động, tên máy; cập nhật mỗi 30 s. Khi khởi động (và mỗi lần cập nhật) thấy dấu vết của PID khác còn sống,
/// cập nhật trong 60 s gần nhất → log Warning "Phát hiện nhiều tiến trình cùng dùng CSDL". Chỉ cảnh báo, không chặn khởi động.
/// Tệp không phải dữ liệu nghiệp vụ; khi dừng chỉ ghi thêm dòng <c>stopped=…</c> (không xóa tệp nào).
/// </summary>
public sealed class SqliteInstanceMarker : IDisposable
{
    public const string WarningMessage = "Phát hiện nhiều tiến trình cùng dùng CSDL";
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan Freshness = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RepeatWarning = TimeSpan.FromMinutes(10);

    private readonly ILogger logger;
    private readonly TimeProvider time;
    private readonly int pid = Environment.ProcessId;
    private readonly string machine = Environment.MachineName;
    private readonly DateTimeOffset startedAt;
    private readonly ITimer timer;
    private readonly object sync = new();
    private DateTimeOffset lastWarning = DateTimeOffset.MinValue;
    private bool disposed;

    private SqliteInstanceMarker(string path, ILogger logger, TimeProvider time, TimeSpan interval)
    {
        MarkerPath = path;
        this.logger = logger;
        this.time = time;
        startedAt = time.GetUtcNow();
        Beat();
        timer = time.CreateTimer(static state => ((SqliteInstanceMarker)state!).Beat(), this, interval, interval);
    }

    public string MarkerPath { get; }
    /// <summary>Số lần đã cảnh báo nhiều tiến trình (để kiểm thử).</summary>
    public int Warnings { get; private set; }

    /// <summary>Bắt đầu ghi dấu vết cho CSDL của <paramref name="connectionString"/>; null nếu là CSDL bộ nhớ.</summary>
    public static SqliteInstanceMarker? Start(string connectionString, ILogger logger, TimeProvider? time = null, TimeSpan? interval = null)
    {
        var path = MarkerPathFor(connectionString);
        return path is null ? null : new SqliteInstanceMarker(path, logger, time ?? TimeProvider.System, interval ?? DefaultInterval);
    }

    /// <summary><c>App_Data/msa-analyzer.db</c> → <c>App_Data/msa-analyzer.instance</c>.</summary>
    public static string? MarkerPathFor(string connectionString)
    {
        var options = new SqliteConnectionStringBuilder(connectionString);
        if (options.Mode == SqliteOpenMode.Memory || string.IsNullOrEmpty(options.DataSource) || options.DataSource == ":memory:") return null;
        return Path.ChangeExtension(SqliteWriteGateRegistry.NormalizePath(options.DataSource), ".instance");
    }

    private void Beat()
    {
        lock (sync)
        {
            if (disposed) return;
            var now = time.GetUtcNow();
            try
            {
                if (ReadOther(now) is { } other && now - lastWarning >= RepeatWarning)
                {
                    lastWarning = now;
                    Warnings++;
                    logger.LogWarning("{Message}: tiến trình {OtherPid} trên máy {OtherMachine} (khởi động {OtherStarted:o}, cập nhật {OtherUpdated:o}) " +
                        "và tiến trình hiện tại {Pid} cùng ghi {Database}. Cổng ghi chỉ đúng khi một tiến trình (ADR-003 §4.5.7, ADR-004).",
                        WarningMessage, other.Pid, other.Machine, other.Started, other.Updated, pid, MarkerPath);
                }
                var text = string.Create(CultureInfo.InvariantCulture,
                    $"pid={pid}\nmachine={machine}\nstarted={startedAt:o}\nupdated={now:o}\n");
                File.WriteAllText(MarkerPath, text, new UTF8Encoding(false));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(e, "Không ghi được tệp dấu vết tiến trình {Path}.", MarkerPath);
            }
        }
    }

    private sealed record Other(int Pid, string Machine, DateTimeOffset Started, DateTimeOffset Updated);

    private Other? ReadOther(DateTimeOffset now)
    {
        if (!File.Exists(MarkerPath)) return null;
        var values = File.ReadAllLines(MarkerPath).Select(line => line.Split('=', 2)).Where(x => x.Length == 2)
            .ToDictionary(x => x[0].Trim(), x => x[1].Trim(), StringComparer.OrdinalIgnoreCase);
        if (!values.TryGetValue("pid", out var rawPid) || !int.TryParse(rawPid, NumberStyles.None, CultureInfo.InvariantCulture, out var otherPid)) return null;
        var otherMachine = values.GetValueOrDefault("machine") ?? "";
        if (otherPid == pid && string.Equals(otherMachine, machine, StringComparison.OrdinalIgnoreCase)) return null;
        if (values.ContainsKey("stopped")) return null;
        if (!DateTimeOffset.TryParse(values.GetValueOrDefault("updated"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var updated) ||
            now - updated > Freshness) return null;
        DateTimeOffset.TryParse(values.GetValueOrDefault("started"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var started);
        if (string.Equals(otherMachine, machine, StringComparison.OrdinalIgnoreCase) && !IsAlive(otherPid)) return null;
        return new(otherPid, otherMachine, started, updated);
    }

    private static bool IsAlive(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
        }
        timer.Dispose();
        // Không xóa tệp trong thư mục dữ liệu: chỉ đánh dấu đã dừng (nếu tệp còn là của tiến trình này).
        try
        {
            if (File.Exists(MarkerPath) && File.ReadAllText(MarkerPath).Contains($"pid={pid}\n", StringComparison.Ordinal))
                File.AppendAllText(MarkerPath, string.Create(CultureInfo.InvariantCulture, $"stopped={time.GetUtcNow():o}\n"), new UTF8Encoding(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(e, "Không cập nhật được tệp dấu vết tiến trình {Path}.", MarkerPath);
        }
    }
}
