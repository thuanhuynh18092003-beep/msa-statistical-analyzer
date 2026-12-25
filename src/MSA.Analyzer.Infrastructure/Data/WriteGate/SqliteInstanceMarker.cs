using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MSA.Analyzer.Infrastructure.Data.WriteGate;

/// <summary>
/// ADR-003 §4.5.7(2), §4.5.10: dấu vết tiến trình dùng CSDL. Ghi tệp <c>&lt;tên CSDL&gt;.instance</c> cạnh tệp CSDL (mặc định trong <c>App_Data</c>)
/// gồm PID, thời điểm khởi động, tên máy; cập nhật mỗi 30 s. Khi khởi động (và mỗi lần cập nhật) thấy dấu vết của PID khác còn sống,
/// cập nhật trong 60 s gần nhất → log Warning "Phát hiện nhiều tiến trình cùng dùng CSDL". Chỉ cảnh báo, không chặn khởi động.
/// Tệp không phải dữ liệu nghiệp vụ; khi dừng chỉ ghi thêm dòng <c>stopped=…</c> (không xóa tệp nào).
/// <para>TASK-040 (ADR-003 §4.5.10): tệp được ghi <b>bất kể</b> <c>Database:WriteGate:Enabled</c> vì <c>MSA.Backup restore</c> dựa vào nó
/// để từ chối khôi phục khi ứng dụng còn chạy (BUG-039). Quy tắc "còn sống" giống <c>MSA.Backup</c> (L1); đọc/ghi tệp không bao giờ ném
/// ra ngoài (L3); không ghi được tệp thì log Warning, tối đa 1 lần mỗi 10 phút (L4).</para>
/// </summary>
public sealed class SqliteInstanceMarker : IDisposable
{
    public const string WarningMessage = "Phát hiện nhiều tiến trình cùng dùng CSDL";
    /// <summary>L4: phần đầu thông điệp Warning khi không ghi được tệp dấu vết.</summary>
    public const string WriteFailureMessage = "Không ghi được tệp dấu vết tiến trình";
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan Freshness = TimeSpan.FromSeconds(60);
    /// <summary>Dấu vết ghi ngay sau khi tiến trình khởi động: tiến trình mang PID đó khởi động muộn hơn <c>started</c> + 5 s là PID bị dùng lại.</summary>
    public static readonly TimeSpan StartTolerance = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RepeatWarning = TimeSpan.FromMinutes(10);

    private readonly ILogger logger;
    private readonly TimeProvider time;
    private readonly Func<int, IProcessView> openProcess;
    private readonly int pid = Environment.ProcessId;
    private readonly string machine = Environment.MachineName;
    private readonly DateTimeOffset startedAt;
    private readonly ITimer timer;
    private readonly object sync = new();
    private DateTimeOffset lastWarning = DateTimeOffset.MinValue;
    private DateTimeOffset lastWriteFailureWarning = DateTimeOffset.MinValue;
    private bool disposed;

    private SqliteInstanceMarker(string path, ILogger logger, TimeProvider time, TimeSpan interval, Func<int, IProcessView> openProcess)
    {
        MarkerPath = path;
        this.logger = logger;
        this.time = time;
        this.openProcess = openProcess;
        startedAt = time.GetUtcNow();
        Beat();
        timer = time.CreateTimer(static state => ((SqliteInstanceMarker)state!).Beat(), this, interval, interval);
    }

    public string MarkerPath { get; }
    /// <summary>Số lần đã cảnh báo nhiều tiến trình (để kiểm thử).</summary>
    public int Warnings { get; private set; }
    /// <summary>L4: số lần đã log Warning vì không ghi được tệp dấu vết (để kiểm thử).</summary>
    public int WriteFailureWarnings { get; private set; }

    /// <summary>Bắt đầu ghi dấu vết cho CSDL của <paramref name="connectionString"/>; null nếu là CSDL bộ nhớ.</summary>
    public static SqliteInstanceMarker? Start(string connectionString, ILogger logger, TimeProvider? time = null, TimeSpan? interval = null) =>
        Start(connectionString, logger, time, interval, OpenSystemProcess);

    /// <summary>Như <see cref="Start(string, ILogger, TimeProvider?, TimeSpan?)"/>, với điểm thay thế cách đọc tiến trình (chỉ để kiểm thử, L1).</summary>
    internal static SqliteInstanceMarker? Start(string connectionString, ILogger logger, TimeProvider? time, TimeSpan? interval,
        Func<int, IProcessView> openProcess)
    {
        var path = MarkerPathFor(connectionString);
        return path is null ? null : new SqliteInstanceMarker(path, logger, time ?? TimeProvider.System, interval ?? DefaultInterval, openProcess);
    }

    /// <summary><c>App_Data/msa-analyzer.db</c> → <c>App_Data/msa-analyzer.instance</c>.</summary>
    public static string? MarkerPathFor(string connectionString)
    {
        var options = new SqliteConnectionStringBuilder(connectionString);
        if (options.Mode == SqliteOpenMode.Memory || string.IsNullOrEmpty(options.DataSource) || options.DataSource == ":memory:") return null;
        return Path.ChangeExtension(SqliteWriteGateRegistry.NormalizePath(options.DataSource), ".instance");
    }

    /// <summary>Tiến trình ở máy khác (CSDL trên thư mục chia sẻ): còn chạy nếu dấu vết cập nhật trong khoảng này (như <c>MSA.Backup</c>).</summary>
    public static readonly TimeSpan RemoteFreshness = TimeSpan.FromSeconds(120);

    /// <summary>
    /// TASK-039 mục 2 (R2-8): ứng dụng còn chạy trên CSDL của <paramref name="connectionString"/> không, theo đúng quy tắc của
    /// <c>MSA.Backup restore</c> (ADR-003 §4.5.10; <c>SqliteBackupTool.RunningInstance</c>): không có tệp hoặc có dòng <c>stopped=</c> → không chạy;
    /// cùng máy → PID còn sống (quy tắc L1 của <see cref="IsAlive"/>); khác máy → <c>updated</c> trong <see cref="RemoteFreshness"/>;
    /// tệp không đọc được hoặc sai định dạng → coi là còn chạy (an toàn). Trả thông điệp tiếng Việt khi còn chạy, null nếu không.
    /// CSDL bộ nhớ: null.
    /// </summary>
    public static string? RunningInstance(string connectionString, TimeProvider? time = null) =>
        RunningInstance(connectionString, time ?? TimeProvider.System, OpenSystemProcess);

    internal static string? RunningInstance(string connectionString, TimeProvider time, Func<int, IProcessView> openProcess)
    {
        var marker = MarkerPathFor(connectionString);
        if (marker is null) return null;
        const string stopHint = "Dừng ứng dụng (dừng App Pool/dịch vụ hoặc đặt app_offline.htm) rồi chạy lại.";
        Dictionary<string, string>? values = null;
        string? problem = null;
        // Ứng dụng ghi lại tệp mỗi 30 s (cắt rồi ghi): đọc lỗi hoặc tệp rỗng giữa chừng thì thử lại vài lần.
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            if (!File.Exists(marker)) return null;
            try
            {
                using var stream = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                values = reader.ReadToEnd().Split('\n').Select(line => line.Split('=', 2)).Where(x => x.Length == 2)
                    .GroupBy(x => x[0].Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Last()[1].Trim(), StringComparer.OrdinalIgnoreCase);
                if (values.ContainsKey("pid")) break;
                problem = "không có dòng pid=";
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problem = e.Message;
                values = null;
            }
            Thread.Sleep(200);
        }
        if (values is null || !values.ContainsKey("pid"))
            return $"Không đọc được tệp dấu vết tiến trình {marker} ({problem}) nên không xác định được ứng dụng đã dừng hay chưa. {stopHint}";
        if (values.ContainsKey("stopped")) return null;
        if (!int.TryParse(values["pid"], NumberStyles.None, CultureInfo.InvariantCulture, out var otherPid) ||
            !DateTimeOffset.TryParse(values.GetValueOrDefault("started"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var started) ||
            !DateTimeOffset.TryParse(values.GetValueOrDefault("updated"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var updated))
            return $"Tệp dấu vết tiến trình {marker} sai định dạng nên không xác định được ứng dụng đã dừng hay chưa. {stopHint}";
        var otherMachine = values.GetValueOrDefault("machine") ?? "";
        var running = string.Equals(otherMachine, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
            ? IsAlive(otherPid, started, openProcess)
            : time.GetUtcNow() - updated <= RemoteFreshness;
        return running
            ? $"Ứng dụng còn đang chạy trên CSDL này: tiến trình {otherPid} trên máy {otherMachine} (khởi động " +
              $"{started.ToString("o", CultureInfo.InvariantCulture)}, dấu vết cập nhật {updated.ToString("o", CultureInfo.InvariantCulture)}, " +
              $"tệp {Path.GetFileName(marker)}). {stopHint}"
            : null;
    }

    /// <summary>Một nhịp: đọc dấu vết của tiến trình khác (cảnh báo nếu còn chạy), rồi ghi dấu vết của tiến trình này. Không bao giờ ném (L3).</summary>
    internal void Beat()
    {
        lock (sync)
        {
            if (disposed) return;
            var now = time.GetUtcNow();
            Other? other = null;
            try
            {
                other = ReadOther(now);
            }
            catch (Exception e) when (IsRecoverable(e))
            {
                // L3: tệp hỏng/không đọc được không phải dữ liệu nghiệp vụ → bỏ qua, ghi đè bằng dấu vết của tiến trình này.
                logger.LogDebug(e, "Không đọc được tệp dấu vết tiến trình {Path}; bỏ qua và ghi đè.", MarkerPath);
            }
            if (other is not null && now - lastWarning >= RepeatWarning)
            {
                lastWarning = now;
                Warnings++;
                logger.LogWarning("{Message}: tiến trình {OtherPid} trên máy {OtherMachine} (khởi động {OtherStarted:o}, cập nhật {OtherUpdated:o}) " +
                    "và tiến trình hiện tại {Pid} cùng ghi {Database}. Cổng ghi chỉ đúng khi một tiến trình (ADR-003 §4.5.7, ADR-004).",
                    WarningMessage, other.Pid, other.Machine, other.Started, other.Updated, pid, MarkerPath);
            }
            try
            {
                var text = string.Create(CultureInfo.InvariantCulture,
                    $"pid={pid}\nmachine={machine}\nstarted={startedAt:o}\nupdated={now:o}\n");
                File.WriteAllText(MarkerPath, text, new UTF8Encoding(false));
            }
            catch (Exception e) when (IsRecoverable(e))
            {
                // L4: Warning (không phải Debug) để thấy được trong nhật ký Production; tối đa 1 lần mỗi 10 phút; không chặn khởi động.
                if (now - lastWriteFailureWarning >= RepeatWarning)
                {
                    lastWriteFailureWarning = now;
                    WriteFailureWarnings++;
                    logger.LogWarning(e, "{Message} {Path}: MSA.Backup restore sẽ không nhận biết được ứng dụng đang chạy khi nhàn rỗi; " +
                        "cảnh báo nhiều tiến trình không hoạt động. Kiểm quyền ghi của tài khoản chạy ứng dụng trên thư mục CSDL " +
                        "(ADR-003 §4.5.10, deployment.md §7.3). Lỗi: {Error}",
                        WriteFailureMessage, MarkerPath, e.Message);
                }
            }
        }
    }

    private sealed record Other(int Pid, string Machine, DateTimeOffset Started, DateTimeOffset Updated);

    private Other? ReadOther(DateTimeOffset now)
    {
        if (!File.Exists(MarkerPath)) return null;
        string content;
        using (var stream = new FileStream(MarkerPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            content = reader.ReadToEnd();
        // L3: khóa trùng (kể cả khác hoa/thường) → dòng cuối thắng, như MSA.Backup.
        var values = content.Split('\n').Select(line => line.Split('=', 2)).Where(x => x.Length == 2)
            .GroupBy(x => x[0].Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last()[1].Trim(), StringComparer.OrdinalIgnoreCase);
        if (!values.TryGetValue("pid", out var rawPid) || !int.TryParse(rawPid, NumberStyles.None, CultureInfo.InvariantCulture, out var otherPid)) return null;
        var otherMachine = values.GetValueOrDefault("machine") ?? "";
        if (otherPid == pid && string.Equals(otherMachine, machine, StringComparison.OrdinalIgnoreCase)) return null;
        if (values.ContainsKey("stopped")) return null;
        if (!DateTimeOffset.TryParse(values.GetValueOrDefault("updated"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var updated) ||
            now - updated > Freshness) return null;
        // Thiếu/sai started: tệp sai định dạng → ứng dụng bỏ qua (ADR-003 §4.5.10 mục 3; công cụ thì từ chối).
        if (!DateTimeOffset.TryParse(values.GetValueOrDefault("started"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var started))
            return null;
        if (string.Equals(otherMachine, machine, StringComparison.OrdinalIgnoreCase) && !IsAlive(otherPid, started, openProcess)) return null;
        return new(otherPid, otherMachine, started, updated);
    }

    /// <summary>
    /// L1 (ADR-003 §4.5.10 mục 2), cùng quy tắc với <c>MSA.Backup</c> (<c>SqliteBackupTool.IsSameProcessAlive</c>):
    /// không có tiến trình mang PID → chết; đã thoát → chết; đọc được <c>StartTime</c> và tiến trình khởi động sau
    /// <paramref name="markerStarted"/> + 5 s → chết (PID bị dùng lại); <b>không đọc được</b> (<see cref="Win32Exception"/> khi khác tài khoản,
    /// <see cref="InvalidOperationException"/>, <see cref="NotSupportedException"/>) → <b>còn sống</b> (ưu tiên cảnh báo thừa hơn bỏ sót).
    /// </summary>
    internal static bool IsAlive(int processId, DateTimeOffset markerStarted, Func<int, IProcessView> openProcess)
    {
        IProcessView process;
        try
        {
            process = openProcess(processId);
        }
        catch (ArgumentException)
        {
            return false; // không có tiến trình nào mang PID này
        }
        using (process)
        {
            try
            {
                if (process.HasExited) return false;
                return new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero) <= markerStarted.ToUniversalTime().Add(StartTolerance);
            }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                return true; // không có quyền đọc tiến trình (ví dụ w3wp chạy bằng IIS AppPool\MSA): tiến trình có tồn tại → coi là còn sống
            }
        }
    }

    /// <summary>Phần của <see cref="Process"/> mà <see cref="IsAlive"/> dùng; thay được trong kiểm thử để tạo các nhánh lỗi (L1).</summary>
    internal interface IProcessView : IDisposable
    {
        bool HasExited { get; }
        DateTime StartTime { get; }
    }

    private sealed class SystemProcessView(Process process) : IProcessView
    {
        public bool HasExited => process.HasExited;
        public DateTime StartTime => process.StartTime;
        public void Dispose() => process.Dispose();
    }

    private static IProcessView OpenSystemProcess(int processId) => new SystemProcessView(Process.GetProcessById(processId));

    /// <summary>L3: mọi ngoại lệ khi đọc/ghi tệp phụ đều bỏ qua được, trừ lỗi nghiêm trọng của runtime.</summary>
    private static bool IsRecoverable(Exception e) => e is not (OutOfMemoryException or StackOverflowException or AccessViolationException);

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
        catch (Exception e) when (IsRecoverable(e))
        {
            logger.LogDebug(e, "Không cập nhật được tệp dấu vết tiến trình {Path}.", MarkerPath);
        }
    }
}
