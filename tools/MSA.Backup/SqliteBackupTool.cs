using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace MSA.Backup;

/// <summary>Loại bản sao (ADR-004 §4.7); mỗi loại có quy tắc giữ lại riêng.</summary>
public enum BackupKind { Intraday, Daily, Weekly, Monthly, PreDeploy }

/// <summary>Kết quả kiểm tra một tệp CSDL/bản sao.</summary>
public sealed record VerificationResult(string IntegrityCheck, long ForeignKeyViolations, string? LastMigration,
    IReadOnlyDictionary<string, long> Counts, string? Error)
{
    public bool IsValid => Error is null && IntegrityCheck == "ok" && ForeignKeyViolations == 0;

    public string CountsText => string.Join(";", Counts.Select(c => string.Create(CultureInfo.InvariantCulture, $"{c.Key}={c.Value}")));
}

/// <summary>Kết quả <c>PRAGMA wal_checkpoint(TRUNCATE)</c>: busy = 1 nghĩa là chưa checkpoint hết vì còn người đọc/ghi.</summary>
public sealed record CheckpointResult(long Busy, long LogFrames, long CheckpointedFrames);

public sealed record BackupResult(bool Success, string? FilePath, long SizeBytes, string? Sha256, VerificationResult? Verification,
    TimeSpan Elapsed, IReadOnlyList<string> Pruned, string? Warning, string? Error, CheckpointResult? Checkpoint);

public sealed record RestoreResult(bool Success, string? PreviousFilesDirectory, string? Sha256, VerificationResult? Verification, string? Error,
    string? Warning = null);

/// <summary>
/// TASK-032 (ADR-004 §4.7): sao lưu trực tuyến CSDL SQLite bằng Online Backup API (ứng dụng vẫn chạy, chế độ WAL nên ứng dụng vẫn ghi được),
/// kiểm tra bản sao (<c>integrity_check</c>, <c>foreign_key_check</c>, migration, số dòng bảng chính), SHA-256, nhật ký sao lưu,
/// xoay vòng bản cũ cùng loại; khôi phục có kiểm tra và giữ lại CSDL hiện tại. Không bao giờ tạo CSDL mới ở đường dẫn nguồn.
/// </summary>
public static partial class SqliteBackupTool
{
    public const string JournalFileName = "backup-log.txt";
    public const string ShaExtension = ".sha256";
    public const string InvalidExtension = ".invalid";
    private const string PartialExtension = ".partial";

    /// <summary>Bảng chính được đếm (bảng không có trong bản sao cũ thì bỏ qua).</summary>
    public static readonly string[] CountedTables = ["AnalysisStudies", "GrrAnalysisRuns", "ArrAnalysisRuns", "ReportRecords"];

    /// <summary>
    /// Giữ lại mặc định (ADR-004 §4.7): bản trong ngày 7 <b>ngày</b>; hằng ngày 14 bản; hằng tuần 8 bản; hằng tháng 12 bản;
    /// trước triển khai 5 bản.
    /// </summary>
    public static int DefaultKeep(BackupKind kind) => kind switch
    {
        BackupKind.Intraday => 7,
        BackupKind.Daily => 14,
        BackupKind.Weekly => 8,
        BackupKind.Monthly => 12,
        BackupKind.PreDeploy => 5,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public static string KindName(BackupKind kind) => kind.ToString().ToLowerInvariant();

    // ---------- Sao lưu ----------

    /// <param name="database">Tệp CSDL nguồn (phải tồn tại).</param>
    /// <param name="targetDirectory">Thư mục chứa bản sao (tạo nếu chưa có).</param>
    /// <param name="keep">Số bản (hoặc số ngày với <see cref="BackupKind.Intraday"/>) giữ lại; null = mặc định.</param>
    /// <param name="checkpoint">Sau khi bản sao đạt: <c>PRAGMA wal_checkpoint(TRUNCATE)</c> trên nguồn (sao lưu đêm, ADR-003 §4.2).</param>
    public static BackupResult Backup(string database, string targetDirectory, BackupKind kind, int? keep = null, bool checkpoint = false,
        TimeProvider? time = null)
    {
        time ??= TimeProvider.System;
        var watch = Stopwatch.StartNew();
        var source = Path.GetFullPath(database);
        if (!File.Exists(source))
            return new(false, null, 0, null, null, watch.Elapsed, [], null, $"Không thấy tệp CSDL nguồn: {source}", null);
        var target = Path.GetFullPath(targetDirectory);
        Directory.CreateDirectory(target);
        var now = time.GetLocalNow();
        var baseName = Path.GetFileNameWithoutExtension(source);
        var final = UniqueBackupPath(target, baseName, kind, now);
        var partial = final + PartialExtension;
        try
        {
            CopyOnline(source, partial);
        }
        catch (SqliteException e)
        {
            TryDelete(partial);
            DeleteSidecars(partial);
            var error = $"Sao lưu thất bại (SQLite {e.SqliteErrorCode}): {e.Message}";
            AppendJournal(target, final, now, "LOI", kind, 0, null, null, watch.Elapsed, error);
            return new(false, null, 0, null, null, watch.Elapsed, [], null, error, null);
        }

        var verification = Verify(partial);
        DeleteSidecars(partial);
        var sha = Sha256(partial);
        var size = new FileInfo(partial).Length;
        if (!verification.IsValid)
        {
            var invalid = final + InvalidExtension;
            File.Move(partial, invalid);
            var error = "Bản sao không hợp lệ: " + Describe(verification);
            AppendJournal(target, invalid, now, "LOI", kind, size, sha, verification, watch.Elapsed, error);
            return new(false, invalid, size, sha, verification, watch.Elapsed, [], null, error, null);
        }
        File.Move(partial, final);
        File.WriteAllText(final + ShaExtension, $"{sha}  {Path.GetFileName(final)}\n", new UTF8Encoding(false));
        var warning = CompareWithPrevious(target, verification);
        AppendJournal(target, final, now, "OK", kind, size, sha, verification, watch.Elapsed, warning);
        var pruned = Prune(target, baseName, kind, keep ?? DefaultKeep(kind), now, keepPath: final);
        CheckpointResult? checkpointResult = null;
        if (checkpoint)
        {
            try { checkpointResult = Checkpoint(source); }
            catch (SqliteException e) { warning = Join(warning, $"Checkpoint thất bại (SQLite {e.SqliteErrorCode}): {e.Message}"); }
        }
        return new(true, final, size, sha, verification, watch.Elapsed, pruned, warning, null, checkpointResult);
    }

    /// <summary>
    /// Online Backup API một bước (<c>sqlite3_backup_step(-1)</c>): bản sao là ảnh nhất quán tại một thời điểm. Ở chế độ WAL, ứng dụng vẫn ghi được
    /// trong lúc sao lưu. Nguồn mở <c>Mode=ReadWrite</c> (không tạo tệp mới nếu thiếu). Bận thì thử lại tối đa 5 lần.
    /// </summary>
    private static void CopyOnline(string source, string destination)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var from = new SqliteConnection(ConnectionString(source, SqliteOpenMode.ReadWrite));
                using var to = new SqliteConnection(ConnectionString(destination, SqliteOpenMode.ReadWriteCreate));
                from.Open();
                to.Open();
                from.BackupDatabase(to);
                return;
            }
            catch (SqliteException e) when (IsBusy(e.SqliteErrorCode) && attempt < 5)
            {
                TryDelete(destination);
                Thread.Sleep(TimeSpan.FromSeconds(attempt));
            }
        }
    }

    // ---------- Kiểm tra ----------

    /// <summary>
    /// Kiểm tra một tệp CSDL: <c>PRAGMA integrity_check</c> (phải là "ok"), <c>pragma_foreign_key_check</c> (phải 0 dòng), migration cuối,
    /// số dòng các bảng chính. Không sửa dữ liệu; không tạo tệp mới nếu đường dẫn không tồn tại.
    /// </summary>
    public static VerificationResult Verify(string file)
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        if (!File.Exists(file)) return new("(không chạy)", 0, null, counts, $"Không thấy tệp: {file}");
        try
        {
            using var connection = new SqliteConnection(ConnectionString(file, SqliteOpenMode.ReadWrite));
            connection.Open();
            var messages = new List<string>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA integrity_check(20)";
                using var reader = command.ExecuteReader();
                while (reader.Read()) messages.Add(reader.GetString(0));
            }
            var integrity = messages is ["ok"] ? "ok" : string.Join(" | ", messages);
            var foreignKeys = Scalar(connection, "SELECT COUNT(*) FROM pragma_foreign_key_check");
            var tables = new HashSet<string>(StringComparer.Ordinal);
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
                using var reader = command.ExecuteReader();
                while (reader.Read()) tables.Add(reader.GetString(0));
            }
            string? migration = null;
            if (tables.Contains("__EFMigrationsHistory"))
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT MAX(MigrationId) FROM __EFMigrationsHistory";
                    migration = command.ExecuteScalar() as string;
                }
            foreach (var table in CountedTables.Where(tables.Contains))
                counts[table] = Scalar(connection, $"SELECT COUNT(*) FROM \"{table}\"");
            return new(integrity, foreignKeys, migration, counts, null);
        }
        catch (SqliteException e)
        {
            return new("(lỗi)", 0, null, counts, $"SQLite {e.SqliteErrorCode}: {e.Message}");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    public static string Describe(VerificationResult v) => v.Error ??
        $"integrity_check={v.IntegrityCheck}; foreign_key_check={v.ForeignKeyViolations}; migration={v.LastMigration ?? "(không có)"}; {v.CountsText}";

    public static string Sha256(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    // ---------- Xoay vòng ----------

    [GeneratedRegex(@"^(?<base>.+)_(?<kind>intraday|daily|weekly|monthly|predeploy)_(?<stamp>\d{8}_\d{6})(?:_(?<n>\d+))?\.db$",
        RegexOptions.CultureInvariant)]
    private static partial Regex BackupName();

    /// <summary>
    /// Xóa bản sao cũ <b>cùng tên CSDL và cùng loại</b> theo tên tệp (không đụng tệp khác trong thư mục, bản <c>.invalid</c>, loại khác).
    /// <see cref="BackupKind.Intraday"/>: giữ bản trong <paramref name="keep"/> ngày gần nhất; loại khác: giữ <paramref name="keep"/> bản mới nhất.
    /// Không bao giờ xóa <paramref name="keepPath"/> (bản vừa tạo). Trả về các tệp đã xóa.
    /// </summary>
    public static IReadOnlyList<string> Prune(string directory, string baseName, BackupKind kind, int keep, DateTimeOffset now, string? keepPath = null)
    {
        if (keep < 1) throw new ArgumentOutOfRangeException(nameof(keep), "Số bản giữ lại phải ≥ 1.");
        var candidates = new List<(string Path, DateTime Stamp, int N)>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.db"))
        {
            var match = BackupName().Match(Path.GetFileName(path));
            if (!match.Success || match.Groups["base"].Value != baseName || match.Groups["kind"].Value != KindName(kind)) continue;
            var stamp = DateTime.ParseExact(match.Groups["stamp"].Value, "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            var n = match.Groups["n"].Success ? int.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture) : 1;
            candidates.Add((path, stamp, n));
        }
        var ordered = candidates.OrderByDescending(c => c.Stamp).ThenByDescending(c => c.N).ToList();
        var remove = kind == BackupKind.Intraday
            ? ordered.Where(c => c.Stamp < now.DateTime.Date.AddDays(-(keep - 1))).ToList()
            : ordered.Skip(keep).ToList();
        var deleted = new List<string>();
        foreach (var (path, _, _) in remove)
        {
            if (keepPath is not null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(keepPath), StringComparison.OrdinalIgnoreCase)) continue;
            File.Delete(path);
            TryDelete(path + ShaExtension);
            deleted.Add(path);
        }
        return deleted;
    }

    // ---------- Checkpoint ----------

    public static CheckpointResult Checkpoint(string database)
    {
        using var connection = new SqliteConnection(ConnectionString(Path.GetFullPath(database), SqliteOpenMode.ReadWrite));
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
        using var reader = command.ExecuteReader();
        reader.Read();
        return new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
    }

    // ---------- Khôi phục ----------

    /// <summary>Tên tham số dòng lệnh cho phép khôi phục bản sao không có tệp <c>.sha256</c> (SR-032-04).</summary>
    public const string AllowMissingShaOption = "allow-missing-sha256";

    /// <summary>
    /// Điểm chèn lỗi cho kiểm thử (SR-032-05): gọi tại các bước <c>staged</c> (TASK-040: đã chép <c>.restoring</c>, chưa kiểm), <c>sidecars-moved</c> (đã chuyển <c>-wal</c>/<c>-shm</c>, chưa thay tệp CSDL)
    /// và <c>replaced</c> (đã đặt bản khôi phục, chưa bật WAL/kiểm tra lại). Phạm vi theo luồng gọi (<see cref="AsyncLocal{T}"/>).
    /// Chỉ dùng trong kiểm thử; dòng lệnh không bao giờ gán giá trị này.
    /// </summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static readonly AsyncLocal<Action<string>?> FaultInjection = new();

    private static void Fault(string step) => FaultInjection.Value?.Invoke(step);

    /// <summary>
    /// Khôi phục <paramref name="backupFile"/> vào <paramref name="database"/> (backup-restore.md §5):
    /// <list type="number">
    /// <item>SR-032-04: bắt buộc có tệp <c>.sha256</c> cạnh bản sao và SHA-256 phải khớp; thiếu tệp thì từ chối, trừ khi
    /// <paramref name="allowMissingSha256"/> (khi đó kết quả có cảnh báo);</item>
    /// <item>kiểm tra bản sao trên bản chép tạm <c>.restoring</c> (không mở chính bản sao);</item>
    /// <item>từ chối khi ứng dụng còn chạy: (a) có handle đang mở tệp CSDL/<c>-wal</c>; (b) BUG-039: tệp dấu vết tiến trình
    /// <c>&lt;tên CSDL&gt;.instance</c> (DEV-FIX-031A) cho thấy tiến trình ứng dụng còn sống, kể cả khi ứng dụng nhàn rỗi và pool kết nối
    /// đã nhả tệp (<see cref="RunningInstance"/>);</item>
    /// <item>giữ khóa chặn (chỉ chia sẻ quyền xóa/đổi tên) trên tệp CSDL và <c>-wal</c>/<c>-shm</c> trong lúc chuyển tệp, để không tiến trình
    /// nào mở được CSDL cũ giữa chừng;</item>
    /// <item><b>giữ lại</b> CSDL hiện tại và <c>-wal</c>/<c>-shm</c> trong thư mục <c>_before_restore_&lt;thời điểm&gt;</c> (không xóa);
    /// thay tệp CSDL bằng <see cref="File.Replace(string, string, string?, bool)"/> nên đường dẫn CSDL không có lúc nào vắng tệp;</item>
    /// <item>SR-032-05: lỗi ở bất kỳ bước chuyển tệp nào, hoặc CSDL sau khôi phục không hợp lệ → hoàn tác: đưa CSDL cũ và
    /// <c>-wal</c>/<c>-shm</c> về chỗ cũ (đích không bao giờ bị bỏ trống);</item>
    /// <item>bật lại WAL, kiểm tra lại;</item>
    /// <item>TASK-040: đích có thuộc tính chỉ đọc hoặc không có quyền ghi → từ chối, thông điệp tiếng Việt; mọi đường thoát đều xóa <c>.restoring</c>.</item>
    /// <item>DEV-FIX-040A: kiểm quyền ghi tệp đích và thư mục CSDL trước khi chép (BUG-044); gỡ ReadOnly của <c>.restoring</c> và kiểm CSDL đích ghi được
    /// sau khi thay (BUG-042); mọi ngoại lệ sau khi bắt đầu chuyển tệp đều hoàn tác (BUG-043).</item>
    /// </list>
    /// </summary>
    public static RestoreResult Restore(string backupFile, string database, TimeProvider? time = null, bool allowMissingSha256 = false)
    {
        time ??= TimeProvider.System;
        var backup = Path.GetFullPath(backupFile);
        var target = Path.GetFullPath(database);
        if (!File.Exists(backup)) return new(false, null, null, null, $"Không thấy bản sao: {backup}");
        var sha = Sha256(backup);
        string? warning = null;
        if (File.Exists(backup + ShaExtension))
        {
            var expected = File.ReadAllText(backup + ShaExtension).Split(' ', 2)[0].Trim();
            if (!string.Equals(expected, sha, StringComparison.OrdinalIgnoreCase))
                return new(false, null, sha, null, $"SHA-256 của bản sao ({sha}) khác tệp {Path.GetFileName(backup + ShaExtension)} ({expected}).");
        }
        else if (!allowMissingSha256)
        {
            return new(false, null, sha, null,
                $"Thiếu tệp {Path.GetFileName(backup + ShaExtension)} cạnh bản sao nên không đối chiếu được SHA-256 (chép kèm tệp .sha256 từ thư mục sao lưu/NAS). " +
                $"Nếu chắc chắn bản sao đúng (đã đối chiếu SHA-256 {sha} với backup-log.txt), chạy lại với --{AllowMissingShaOption}.");
        }
        else
        {
            warning = $"CẢNH BÁO: không có tệp {Path.GetFileName(backup + ShaExtension)}; bỏ qua đối chiếu SHA-256 theo --{AllowMissingShaOption}. " +
                      $"SHA-256 bản sao: {sha} — đối chiếu với backup-log.txt.";
        }
        // Kiểm trên bản chép tạm, không mở chính bản sao (giữ nguyên byte của bản sao).
        var directory = Path.GetDirectoryName(target)!;
        var staging = target + ".restoring";
        // DEV-FIX-040A (BUG-044): kiểm quyền ghi trên tệp đích và thư mục CSDL TRƯỚC khi chép bản sao — thiếu quyền (ReadOnly, ACE Deny trên tệp
        // hoặc thư mục, kế thừa hay không) thì từ chối bằng thông điệp tiếng Việt, không tạo bản chép toàn bộ dữ liệu cạnh CSDL.
        if ((NotWritable(target) ?? PrepareStaging(directory, staging, target)) is { } refused)
            return new(false, null, sha, null, refused, warning);
        // TASK-040 (AC-7): mọi đường thoát sau khi bắt đầu tạo bản chép tạm — kể cả ngoại lệ không mong đợi — đều xóa .restoring
        // (bản chép toàn bộ dữ liệu không được nằm lại ngoài thư mục sao lưu). Khi thành công, .restoring đã được chuyển thành CSDL đích.
        RestoreResult result;
        try
        {
            result = RestoreFromStaging(backup, target, directory, staging, sha, warning, time);
        }
        finally
        {
            TryDeleteStaging(staging);
            DeleteSidecars(staging);
        }
        return WithLeftoverStagingWarning(result, staging, directory);
    }

    /// <summary>
    /// DEV-FIX-067 (BUG-045 mục 1): nếu sau mọi đường thoát vẫn không xóa được tệp tạm (<c>.restoring</c> là bản chép toàn bộ dữ liệu, cùng
    /// <c>-wal</c>/<c>-shm</c>/<c>-journal</c> của nó) thì kết quả nêu rõ tệp còn lại, nơi nằm và cách xử lý; "Có thể khởi động lại ứng dụng" không
    /// đứng một mình mà kèm điều kiện xóa tệp tạm trước.
    /// </summary>
    private static RestoreResult WithLeftoverStagingWarning(RestoreResult result, string staging, string directory)
    {
        var left = new[] { staging, staging + "-wal", staging + "-shm", staging + "-journal" }.Where(File.Exists).Select(f => Path.GetFileName(f)).ToList();
        if (left.Count == 0) return result;
        var notice = LeftoverStagingMessage(directory, left);
        return result.Success
            ? result with { Warning = Join(result.Warning, notice) }
            : result with { Error = (result.Error ?? "").Replace(RestartAllowed, RestartAfterCleanup, StringComparison.Ordinal) + " " + notice };
    }

    private const string RestartAllowed = "Có thể khởi động lại ứng dụng.";
    private const string RestartAfterCleanup = "Có thể khởi động lại ứng dụng sau khi xóa tay tệp tạm nêu dưới đây.";

    /// <summary>DEV-FIX-067 (BUG-045): tệp tạm không xóa được (thiếu quyền xóa trong thư mục CSDL).</summary>
    private static string LeftoverStagingMessage(string directory, IReadOnlyList<string> files) =>
        $"CẢNH BÁO: còn tệp tạm {string.Join(", ", files)} trong thư mục CSDL {directory} (bản chép toàn bộ dữ liệu của bản sao) vì công cụ không xóa được " +
        "(tài khoản đang chạy công cụ không có quyền xóa tệp trong thư mục này). Cấp quyền Modify cho tài khoản này trên thư mục đó, xóa tay các tệp tạm này " +
        "rồi mới khởi động lại ứng dụng (backup-restore.md §5).";

    /// <summary>
    /// DEV-FIX-040A (BUG-044): tạo thư mục CSDL nếu chưa có và tạo sẵn tệp tạm <c>.restoring</c> (rỗng) để kiểm quyền tạo tệp trong thư mục CSDL
    /// trước khi chép. Tệp tạm còn sót từ lần trước (kể cả ReadOnly — BUG-042) được xóa trước. DEV-FIX-067 (BUG-045): sau đó xóa chính tệp rỗng vừa tạo
    /// để kiểm quyền xóa (tệp tạm được tạo lại khi chép). Trả về thông điệp tiếng Việt nếu thiếu quyền, ngược lại null.
    /// </summary>
    private static string? PrepareStaging(string directory, string staging, string target)
    {
        try
        {
            Directory.CreateDirectory(directory);
            TryDeleteStaging(staging);
            using var _ = new FileStream(staging, FileMode.Create, FileAccess.Write, FileShare.None);
        }
        catch (UnauthorizedAccessException)
        {
            TryDeleteStaging(staging);
            return DirectoryNotWritableMessage(directory, target, "; chưa thay đổi gì");
        }
        // DEV-FIX-067 (BUG-045 mục 3): kiểm cả quyền XÓA tệp mới tạo trong thư mục CSDL (ACE Deny DE/DC, kế thừa hoặc không) trước khi chép bản sao.
        // Thiếu quyền này thì sau khi chép, bản chép toàn bộ dữ liệu không xóa được và không thay được tệp CSDL → từ chối ngay; chỉ còn tệp rỗng.
        try
        {
            File.Delete(staging);
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            var left = File.Exists(staging)
                ? $" Còn tệp tạm rỗng {Path.GetFileName(staging)} (0 byte, không chứa dữ liệu) trong thư mục này: xóa tay sau khi cấp quyền."
                : "";
            return DirectoryNotDeletableMessage(directory, target, "; chưa thay đổi gì") + left;
        }
        catch (IOException)
        {
            // Tệp tạm đang bị tiến trình khác (ví dụ trình quét virus) giữ tạm: không kết luận được về quyền; đi tiếp như trước DEV-FIX-067
            // (File.Copy ghi đè tệp tạm; mọi đường thoát vẫn dọn và báo nếu còn sót).
            return null;
        }
    }

    private static RestoreResult RestoreFromStaging(string backup, string target, string directory, string staging, string sha, string? warning,
        TimeProvider time)
    {
        File.Copy(backup, staging, overwrite: true);
        // DEV-FIX-040A (BUG-042): File.Copy giữ thuộc tính của bản sao. Bản sao chép từ CD/USB/NAS thường ReadOnly → .restoring ReadOnly thì không xóa
        // được khi từ chối (sót bản chép toàn bộ dữ liệu) và khi thành công CSDL đích ReadOnly (ứng dụng dừng ở migration). Gỡ ReadOnly ngay sau khi chép.
        ClearReadOnly(staging);
        Fault("staged");
        if (!string.Equals(Sha256(staging), sha, StringComparison.Ordinal))
            return new(false, null, sha, null, "Bản chép tạm khác SHA-256 của bản sao.", warning);
        var verification = Verify(staging);
        if (!verification.IsValid)
            return new(false, null, sha, verification, "Bản sao không hợp lệ: " + Describe(verification), warning);
        DeleteSidecars(staging);
        if ((NotWritable(target) ?? InUse(target) ?? RunningInstance(target, time)) is { } busy)
            return new(false, null, sha, verification, busy, warning);

        var existing = new[] { target, target + "-wal", target + "-shm", target + "-journal" }.Where(File.Exists).ToList();
        var guards = new List<FileStream>();
        var guarding = target;
        try
        {
            // Khóa chặn: chỉ chia sẻ quyền xóa/đổi tên (để chính công cụ chuyển được tệp); ứng dụng (SQLite) không mở được tệp, kể cả chỉ đọc.
            foreach (var file in existing)
            {
                guarding = file;
                guards.Add(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Delete));
            }
        }
        catch (IOException)
        {
            foreach (var guard in guards) guard.Dispose();
            return new(false, null, sha, verification, InUseMessage(Path.GetFileName(target)), warning);
        }
        catch (UnauthorizedAccessException)
        {
            // DEV-FIX-040A (BUG-043/044): lỗi quyền không ném ra ngoài với thông điệp .NET tiếng Anh; chưa chuyển tệp nào.
            foreach (var guard in guards) guard.Dispose();
            return new(false, null, sha, verification, NotWritableMessage(guarding), warning);
        }

        string? previous = null;
        var movedSidecars = new List<(string Original, string Kept)>();
        var placedWithoutPrevious = false;
        var creatingKeptDirectory = false;
        try
        {
            try
            {
                if (existing.Count > 0)
                {
                    previous = UniqueDirectory(Path.Combine(directory,
                        "_before_restore_" + time.GetLocalNow().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)));
                    creatingKeptDirectory = true;
                    Directory.CreateDirectory(previous);
                    creatingKeptDirectory = false;
                }
                foreach (var file in existing.Where(f => f != target))
                {
                    var kept = Path.Combine(previous!, Path.GetFileName(file));
                    File.Move(file, kept);
                    movedSidecars.Add((file, kept));
                }
                Fault("sidecars-moved");
                if (existing.Contains(target))
                {
                    // Thay tại chỗ: CSDL cũ chuyển vào thư mục giữ lại, bản khôi phục mang tên CSDL; đường dẫn đích không lúc nào vắng tệp.
                    File.Replace(staging, target, Path.Combine(previous!, Path.GetFileName(target)), ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(staging, target);
                    placedWithoutPrevious = true;
                }
            }
            finally
            {
                foreach (var guard in guards) guard.Dispose();
            }
            Fault("replaced");
            bool writable;
            using (var connection = new SqliteConnection(ConnectionString(target, SqliteOpenMode.ReadWrite)))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                // CSDL do ứng dụng tạo luôn ở chế độ WAL (EF Core); giữ đúng chế độ đó sau khi khôi phục.
                command.CommandText = "PRAGMA journal_mode = 'wal'";
                command.ExecuteScalar();
                writable = CanWrite(connection);
            }
            SqliteConnection.ClearAllPools();
            if (!writable)
            {
                // DEV-FIX-040A (BUG-042 mục 4): CSDL đích không ghi được thì ứng dụng không khởi động được — không báo "Đã khôi phục", hoàn tác.
                var undo = Rollback(target, previous, movedSidecars, placedWithoutPrevious);
                return new(false, undo.Kept ? previous : null, sha, verification,
                    $"CSDL đích {Path.GetFileName(target)} sau khi khôi phục không ghi được (SQLite báo chỉ đọc: thuộc tính ReadOnly hoặc thiếu quyền ghi) " +
                    "nên ứng dụng sẽ không khởi động được. " +
                    $"Kiểm thuộc tính chỉ đọc và quyền Modify của tài khoản chạy công cụ trên thư mục {directory} (backup-restore.md §2) rồi chạy lại. " +
                    undo.Message, warning);
            }
            var after = Verify(target);
            if (!after.IsValid)
            {
                var undo = Rollback(target, previous, movedSidecars, placedWithoutPrevious);
                return new(false, undo.Kept ? previous : null, sha, after,
                    "CSDL sau khôi phục không hợp lệ: " + Describe(after) + " " + undo.Message, warning);
            }
            return new(true, previous, sha, after, null, warning);
        }
        catch (UnauthorizedAccessException)
        {
            // DEV-FIX-040A (BUG-044): thiếu quyền khi tạo _before_restore_* hoặc chuyển tệp — thông điệp tiếng Việt, không in thông điệp .NET tiếng Anh.
            // DEV-FIX-067 (BUG-045 mục 2): tách nguyên nhân — không tạo được thư mục giữ lại (quyền ghi/tạo) khác với không chuyển/thay được tệp (quyền xóa).
            var undo = Rollback(target, previous, movedSidecars, placedWithoutPrevious);
            var cause = creatingKeptDirectory
                ? DirectoryNotWritableMessage(directory, target, "")
                : DirectoryNotDeletableMessage(directory, target, "");
            return new(false, undo.Kept ? previous : null, sha, verification, $"Khôi phục thất bại khi chuyển tệp: {cause} {undo.Message}", warning);
        }
        catch (Exception e)
        {
            // DEV-FIX-040A (BUG-043): MỌI ngoại lệ sau khi đã bắt đầu chuyển tệp đều hoàn tác (SR-032-05), không chỉ IO/Sqlite;
            // ngoại lệ ngoài IO/Sqlite ghi kèm tên loại để người vận hành báo lại.
            var undo = Rollback(target, previous, movedSidecars, placedWithoutPrevious);
            var detail = e is IOException or SqliteException ? e.Message : $"{e.GetType().Name}: {e.Message}";
            return new(false, undo.Kept ? previous : null, sha, verification, $"Khôi phục thất bại khi chuyển tệp ({detail}). {undo.Message}", warning);
        }
    }

    /// <summary>
    /// DEV-FIX-040A (BUG-042 mục 4): CSDL ghi được hay không. Với <c>SQLITE_OPEN_READWRITE</c>, tệp ReadOnly hoặc thiếu quyền ghi được SQLite mở
    /// ở chế độ chỉ đọc mà không báo lỗi (và <c>BEGIN IMMEDIATE</c> trên CSDL chỉ đọc chỉ mở giao dịch đọc), nên hỏi thẳng
    /// <c>sqlite3_db_readonly</c> (không ghi byte nào): 1 = chỉ đọc → ứng dụng sẽ dừng ở migration ("attempt to write a readonly database").
    /// </summary>
    private static bool CanWrite(SqliteConnection connection) => SQLitePCL.raw.sqlite3_db_readonly(connection.Handle, "main") == 0;

    /// <summary>
    /// SR-032-05: đưa CSDL cũ và <c>-wal</c>/<c>-shm</c> từ thư mục giữ lại về đúng chỗ (bản khôi phục dở dang — một bản chép của bản sao — bị bỏ).
    /// Thư mục giữ lại được xóa nếu rỗng sau khi hoàn tác. <c>Kept</c> = thư mục giữ lại vẫn còn (hoàn tác chưa trọn).
    /// </summary>
    private static (string Message, bool Kept) Rollback(string target, string? previous, List<(string Original, string Kept)> movedSidecars,
        bool placedWithoutPrevious)
    {
        SqliteConnection.ClearAllPools();
        var errors = new List<string>();
        var keptDatabase = previous is null ? null : Path.Combine(previous, Path.GetFileName(target));
        try
        {
            // DEV-FIX-040A (BUG-042): bản khôi phục dở dang có thể mang thuộc tính ReadOnly — gỡ để ghi đè/xóa được khi hoàn tác.
            if (File.Exists(target)) ClearReadOnly(target);
            if (keptDatabase is not null && File.Exists(keptDatabase))
            {
                // -wal/-shm cạnh đích lúc này là của bản khôi phục (của CSDL cũ đã nằm trong thư mục giữ lại).
                DeleteSidecars(target);
                File.Move(keptDatabase, target, overwrite: true);
            }
            else if (placedWithoutPrevious && File.Exists(target))
            {
                // Trước khôi phục đích không có CSDL: trả về đúng trạng thái đó.
                File.Delete(target);
                DeleteSidecars(target);
            }
        }
        catch (Exception e)
        {
            // DEV-FIX-040A (BUG-043): mọi lỗi khi hoàn tác đều được báo "HOÀN TÁC CHƯA TRỌN", không ném ra ngoài.
            errors.Add($"{Path.GetFileName(target)}: {e.GetType().Name}: {e.Message}");
        }
        foreach (var (original, kept) in Enumerable.Reverse(movedSidecars))
        {
            try
            {
                if (File.Exists(kept)) File.Move(kept, original, overwrite: true);
            }
            catch (Exception e)
            {
                errors.Add($"{Path.GetFileName(original)}: {e.GetType().Name}: {e.Message}");
            }
        }
        var keptDirectory = previous is not null && Directory.Exists(previous);
        if (keptDirectory && errors.Count == 0 && !Directory.EnumerateFileSystemEntries(previous!).Any())
        {
            try { Directory.Delete(previous!); keptDirectory = false; }
            catch (IOException) { }
        }
        return errors.Count == 0
            ? ("Đã hoàn tác: CSDL đích giữ nguyên như trước khi khôi phục. Có thể khởi động lại ứng dụng.", keptDirectory)
            : ($"HOÀN TÁC CHƯA TRỌN ({string.Join("; ", errors)}). KHÔNG khởi động ứng dụng; chép tay các tệp trong {previous} về {Path.GetDirectoryName(target)} " +
               "(backup-restore.md §5).", true);
    }

    private static string UniqueDirectory(string path)
    {
        var candidate = path;
        for (var n = 2; Directory.Exists(candidate) || File.Exists(candidate); n++) candidate = $"{path}_{n}";
        return candidate;
    }

    private static string InUseMessage(string file) =>
        $"CSDL đang được mở bởi tiến trình khác ({file}). Dừng ứng dụng (app_offline.htm hoặc dừng App Pool/dịch vụ) rồi chạy lại.";

    /// <summary>Thông điệp lỗi nếu CSDL đang được tiến trình khác mở (không mở độc quyền được), ngược lại null.</summary>
    public static string? InUse(string database)
    {
        foreach (var file in new[] { database, database + "-wal" })
        {
            if (!File.Exists(file)) continue;
            try
            {
                using var _ = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                return InUseMessage(Path.GetFileName(file));
            }
            catch (UnauthorizedAccessException)
            {
                return NotWritableMessage(file); // TASK-040: không để lỗi quyền ném ra ngoài (thông điệp .NET tiếng Anh)
            }
        }
        return null;
    }

    /// <summary>
    /// TASK-040 (AC-7, ADR-004 §4.7): thông điệp lỗi (tiếng Việt, nêu tên tệp, nguyên nhân và cách xử lý) nếu tệp CSDL đích hoặc
    /// <c>-wal</c>/<c>-shm</c>/<c>-journal</c> có thuộc tính chỉ đọc hoặc tài khoản đang chạy không có quyền ghi; ngược lại null.
    /// Chỉ mở để kiểm quyền, không ghi byte nào. Tệp đang bị tiến trình khác giữ thì để <see cref="InUse"/> xử lý.
    /// </summary>
    public static string? NotWritable(string database)
    {
        foreach (var file in new[] { database, database + "-wal", database + "-shm", database + "-journal" })
        {
            if (!File.Exists(file)) continue;
            if ((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0) return ReadOnlyMessage(file);
            try
            {
                using var _ = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            }
            catch (UnauthorizedAccessException)
            {
                return NotWritableMessage(file);
            }
            catch (IOException)
            {
                // Đang bị giữ: InUse báo "đang được mở bởi tiến trình khác".
            }
        }
        return null;
    }

    private static string ReadOnlyMessage(string file) =>
        $"Tệp CSDL đích {Path.GetFileName(file)} có thuộc tính chỉ đọc (ReadOnly) nên không khôi phục được; chưa thay đổi gì. " +
        $"Bỏ thuộc tính chỉ đọc (attrib -R \"{file}\" hoặc Properties → bỏ chọn Read-only), kiểm quyền Modify của tài khoản chạy công cụ " +
        "trên thư mục CSDL (backup-restore.md §2) rồi chạy lại.";

    /// <summary>DEV-FIX-040A (BUG-044): thiếu quyền tạo tệp/thư mục trong thư mục CSDL (ACE Deny trên thư mục, kế thừa hoặc không).</summary>
    private static string DirectoryNotWritableMessage(string directory, string target, string state) =>
        $"Tài khoản đang chạy công cụ không có quyền ghi trong thư mục CSDL {directory} (không tạo được tệp tạm/thư mục giữ lại cạnh tệp CSDL đích " +
        $"{Path.GetFileName(target)}) nên không khôi phục được{state}. Cấp quyền Modify cho tài khoản này trên thư mục {directory} " +
        "(backup-restore.md §2, deployment.md §7.3) rồi chạy lại.";

    /// <summary>DEV-FIX-067 (BUG-045): thiếu quyền xóa/đổi tên/thay tệp trong thư mục CSDL (ACE Deny DE/DC), dù vẫn tạo được tệp.</summary>
    private static string DirectoryNotDeletableMessage(string directory, string target, string state) =>
        $"Tài khoản đang chạy công cụ không có quyền xóa/thay tệp trong thư mục CSDL {directory} (không xóa được tệp tạm, không chuyển hay thay được tệp " +
        $"CSDL đích {Path.GetFileName(target)}) nên không khôi phục được{state}. Cấp quyền Modify (gồm quyền xóa) cho tài khoản này trên thư mục {directory} " +
        "(backup-restore.md §2, deployment.md §7.3) rồi chạy lại.";

    private static string NotWritableMessage(string file) =>
        $"Tài khoản đang chạy công cụ không có quyền ghi tệp CSDL đích {Path.GetFileName(file)} nên không khôi phục được; chưa thay đổi gì. " +
        $"Cấp quyền Modify cho tài khoản này trên thư mục {Path.GetDirectoryName(file)} (backup-restore.md §2, deployment.md §7.3) rồi chạy lại.";

    /// <summary>Cùng quy ước với <c>SqliteInstanceMarker.MarkerPathFor</c> (DEV-FIX-031A): <c>…\msa-analyzer.db</c> → <c>…\msa-analyzer.instance</c>.</summary>
    public static string InstanceMarkerPath(string database) => Path.ChangeExtension(Path.GetFullPath(database), ".instance");

    /// <summary>Tiến trình ở máy khác (CSDL trên thư mục chia sẻ): coi là còn chạy nếu dấu vết được cập nhật trong khoảng này (nhịp 30 s).</summary>
    public static readonly TimeSpan RemoteInstanceFreshness = TimeSpan.FromSeconds(120);

    /// <summary>
    /// BUG-039: nhận biết ứng dụng còn chạy trên <paramref name="database"/> qua tệp dấu vết tiến trình <c>&lt;tên CSDL&gt;.instance</c>
    /// (ADR-003 §4.5.7(2), ghi lúc khởi động và mỗi 30 s; khi dừng êm ghi thêm <c>stopped=</c>). Không phụ thuộc pool kết nối: ứng dụng nhàn rỗi,
    /// pool đã đóng kết nối và nhả tệp CSDL thì vẫn bị nhận ra. Trả thông điệp lỗi nếu ứng dụng còn chạy, null nếu không.
    /// <list type="bullet">
    /// <item>Không có tệp, hoặc có dòng <c>stopped=</c>: không còn chạy.</item>
    /// <item>Cùng máy: PID còn sống thì còn chạy — trừ khi đọc được thời điểm khởi động của tiến trình đó và nó khởi động sau <c>started</c>
    /// của dấu vết (PID đã bị tiến trình khác dùng lại sau khi ứng dụng chết đột ngột). Không đọc được (khác tài khoản) thì coi là còn chạy.</item>
    /// <item>Khác máy: còn chạy nếu <c>updated</c> trong <see cref="RemoteInstanceFreshness"/>.</item>
    /// <item>Tệp không đọc được hoặc sai định dạng: từ chối (an toàn), thông điệp hướng dẫn xử lý.</item>
    /// </list>
    /// </summary>
    public static string? RunningInstance(string database, TimeProvider? time = null)
    {
        time ??= TimeProvider.System;
        var marker = InstanceMarkerPath(database);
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
            return $"Không đọc được tệp dấu vết tiến trình {marker} ({problem}) nên không xác định được ứng dụng đã dừng hay chưa. " +
                   "Dừng ứng dụng; nếu chắc chắn ứng dụng đã dừng, đổi tên tệp .instance đó rồi chạy lại.";
        if (values.ContainsKey("stopped")) return null;
        if (!int.TryParse(values["pid"], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ||
            !DateTimeOffset.TryParse(values.GetValueOrDefault("started"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var started) ||
            !DateTimeOffset.TryParse(values.GetValueOrDefault("updated"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var updated))
            return $"Tệp dấu vết tiến trình {marker} sai định dạng nên không xác định được ứng dụng đã dừng hay chưa. " +
                   "Dừng ứng dụng; nếu chắc chắn ứng dụng đã dừng, đổi tên tệp .instance đó rồi chạy lại.";
        var machine = values.GetValueOrDefault("machine") ?? "";
        var running = string.Equals(machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
            ? IsSameProcessAlive(pid, started)
            : time.GetUtcNow() - updated <= RemoteInstanceFreshness;
        return running
            ? $"Ứng dụng còn đang chạy trên CSDL này: tiến trình {pid} trên máy {machine} (khởi động {started.ToString("o", CultureInfo.InvariantCulture)}, " +
              $"dấu vết cập nhật {updated.ToString("o", CultureInfo.InvariantCulture)}, tệp {Path.GetFileName(marker)}). " +
              "Dừng ứng dụng (app_offline.htm hoặc dừng App Pool/dịch vụ) rồi chạy lại."
            : null;
    }

    /// <summary>PID còn sống và (nếu đọc được) khởi động không muộn hơn <paramref name="markerStarted"/> + 5 s (dấu vết ghi sau khi tiến trình khởi động).</summary>
    private static bool IsSameProcessAlive(int pid, DateTimeOffset markerStarted)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(pid);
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
                return new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero) <= markerStarted.ToUniversalTime().AddSeconds(5);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
            {
                // Không có quyền đọc tiến trình (ví dụ w3wp chạy bằng IIS AppPool\MSA): tiến trình có tồn tại → coi là còn chạy.
                return true;
            }
        }
    }

    // ---------- Nhật ký ----------

    private static void AppendJournal(string directory, string file, DateTimeOffset now, string status, BackupKind kind, long size,
        string? sha, VerificationResult? v, TimeSpan elapsed, string? note)
    {
        var journal = Path.Combine(directory, JournalFileName);
        var header = File.Exists(journal) ? "" :
            "# Nhật ký sao lưu MSA (TASK-032). Cột: thời điểm\ttrạng thái\tloại\ttệp\tkích thước (B)\tSHA-256\tintegrity_check\tforeign_key_check\tmigration\tsố dòng\tthời gian (ms)\tghi chú\n";
        // TASK-044 (OBS-44-1): mọi cột một dòng. integrity_check của CSDL hỏng nhiều trang trả nhiều dòng; trước đây cột này không được làm
        // sạch nên dòng nhật ký bị cắt và cột trạng thái của dòng cuối sai.
        var line = string.Join('\t', new[]
        {
            now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture), status, KindName(kind), Path.GetFileName(file),
            size.ToString(CultureInfo.InvariantCulture), sha ?? "", v?.IntegrityCheck ?? "", v?.ForeignKeyViolations.ToString(CultureInfo.InvariantCulture) ?? "",
            v?.LastMigration ?? "", v?.CountsText ?? "", ((long)elapsed.TotalMilliseconds).ToString(CultureInfo.InvariantCulture), note ?? ""
        }.Select(JournalField));
        File.AppendAllText(journal, header + line + "\n", new UTF8Encoding(false));
    }

    /// <summary>Một cột của nhật ký: tab, CR, LF thành khoảng trắng (cột phân cách bằng tab, dòng bằng LF).</summary>
    private static string JournalField(string value) => value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    /// <summary>Ứng dụng chỉ lưu trữ mềm: số dòng bảng chính giảm so với bản OK trước là bất thường → cảnh báo (bản sao vẫn hợp lệ).</summary>
    private static string? CompareWithPrevious(string directory, VerificationResult current)
    {
        var journal = Path.Combine(directory, JournalFileName);
        if (!File.Exists(journal)) return null;
        var last = File.ReadAllLines(journal).Where(l => !l.StartsWith('#')).Select(l => l.Split('\t'))
            .LastOrDefault(c => c.Length >= 10 && c[1] == "OK");
        if (last is null) return null;
        var previous = last[9].Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
            .ToDictionary(p => p[0], p => long.Parse(p[1], CultureInfo.InvariantCulture));
        var decreased = current.Counts.Where(c => previous.TryGetValue(c.Key, out var before) && c.Value < before)
            .Select(c => $"{c.Key} {previous[c.Key]} → {c.Value}").ToList();
        return decreased.Count == 0 ? null : "CẢNH BÁO: số dòng giảm so với bản sao trước (ứng dụng chỉ lưu trữ mềm): " + string.Join(", ", decreased);
    }

    // ---------- Tiện ích ----------

    private static string UniqueBackupPath(string directory, string baseName, BackupKind kind, DateTimeOffset now)
    {
        var stem = $"{baseName}_{KindName(kind)}_{now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}";
        var path = Path.Combine(directory, stem + ".db");
        for (var n = 2; File.Exists(path) || File.Exists(path + InvalidExtension) || File.Exists(path + PartialExtension); n++)
            path = Path.Combine(directory, $"{stem}_{n}.db");
        return path;
    }

    /// <summary>
    /// Lỗi tạm thời đáng thử lại: SQLITE_BUSY (5) hoặc SQLITE_LOCKED (6), kể cả mã mở rộng (Microsoft.Data.Sqlite bật mã mở rộng, ví dụ
    /// 261 = SQLITE_BUSY_RECOVERY khi một kết nối khác đang khôi phục WAL, 517 = SQLITE_BUSY_SNAPSHOT) — so theo mã chính (8 bit thấp).
    /// </summary>
    public static bool IsBusy(int sqliteErrorCode) => (sqliteErrorCode & 0xFF) is 5 or 6;

    private static string ConnectionString(string path, SqliteOpenMode mode) => new SqliteConnectionStringBuilder
    {
        DataSource = path, Mode = mode, Pooling = false, DefaultTimeout = 30
    }.ToString();

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void DeleteSidecars(string path)
    {
        TryDelete(path + "-wal");
        TryDelete(path + "-shm");
        TryDelete(path + "-journal");
    }

    /// <summary>DEV-FIX-040A (BUG-042): bỏ thuộc tính ReadOnly (giữ các thuộc tính khác).</summary>
    private static void ClearReadOnly(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
    }

    /// <summary>
    /// DEV-FIX-040A (BUG-042): xóa tệp tạm <c>.restoring</c>, kể cả khi mang thuộc tính ReadOnly (<see cref="File.Delete"/> từ chối tệp ReadOnly).
    /// Chỉ dùng cho tệp tạm của chính công cụ; <see cref="TryDelete"/> giữ nguyên hành vi với tệp khác (không xóa bản sao ReadOnly khi xoay vòng).
    /// </summary>
    private static void TryDeleteStaging(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            ClearReadOnly(path);
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static string? Join(string? a, string b) => a is null ? b : a + " " + b;
}
