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

public sealed record RestoreResult(bool Success, string? PreviousFilesDirectory, string? Sha256, VerificationResult? Verification, string? Error);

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

    /// <summary>
    /// Khôi phục <paramref name="backupFile"/> vào <paramref name="database"/> (backup-restore.md §5): kiểm SHA-256 (nếu có tệp <c>.sha256</c>)
    /// và kiểm tra bản sao; từ chối nếu CSDL đích đang được mở (ứng dụng chưa dừng); <b>giữ lại</b> CSDL hiện tại và tệp <c>-wal</c>/<c>-shm</c>
    /// trong thư mục <c>_before_restore_&lt;thời điểm&gt;</c> cạnh CSDL (không xóa); chép bản sao, đối chiếu SHA-256, bật lại WAL, kiểm tra lại.
    /// </summary>
    public static RestoreResult Restore(string backupFile, string database, TimeProvider? time = null)
    {
        time ??= TimeProvider.System;
        var backup = Path.GetFullPath(backupFile);
        var target = Path.GetFullPath(database);
        if (!File.Exists(backup)) return new(false, null, null, null, $"Không thấy bản sao: {backup}");
        var sha = Sha256(backup);
        if (File.Exists(backup + ShaExtension))
        {
            var expected = File.ReadAllText(backup + ShaExtension).Split(' ', 2)[0].Trim();
            if (!string.Equals(expected, sha, StringComparison.OrdinalIgnoreCase))
                return new(false, null, sha, null, $"SHA-256 của bản sao ({sha}) khác tệp {Path.GetFileName(backup + ShaExtension)} ({expected}).");
        }
        // Kiểm trên bản chép tạm, không mở chính bản sao (giữ nguyên byte của bản sao).
        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var staging = target + ".restoring";
        File.Copy(backup, staging, overwrite: true);
        if (!string.Equals(Sha256(staging), sha, StringComparison.Ordinal))
        {
            TryDelete(staging);
            return new(false, null, sha, null, "Bản chép tạm khác SHA-256 của bản sao.");
        }
        var verification = Verify(staging);
        if (!verification.IsValid)
        {
            TryDelete(staging);
            DeleteSidecars(staging);
            return new(false, null, sha, verification, "Bản sao không hợp lệ: " + Describe(verification));
        }
        if (InUse(target) is { } busy)
        {
            TryDelete(staging);
            DeleteSidecars(staging);
            return new(false, null, sha, verification, busy);
        }
        string? previous = null;
        var existing = new[] { target, target + "-wal", target + "-shm", target + "-journal" }.Where(File.Exists).ToList();
        if (existing.Count > 0)
        {
            previous = Path.Combine(directory, "_before_restore_" + time.GetLocalNow().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(previous);
            foreach (var file in existing) File.Move(file, Path.Combine(previous, Path.GetFileName(file)));
        }
        DeleteSidecars(staging);
        File.Move(staging, target);
        using (var connection = new SqliteConnection(ConnectionString(target, SqliteOpenMode.ReadWrite)))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            // CSDL do ứng dụng tạo luôn ở chế độ WAL (EF Core); giữ đúng chế độ đó sau khi khôi phục.
            command.CommandText = "PRAGMA journal_mode = 'wal'";
            command.ExecuteScalar();
        }
        SqliteConnection.ClearAllPools();
        var after = Verify(target);
        return after.IsValid
            ? new(true, previous, sha, after, null)
            : new(false, previous, sha, after, "CSDL sau khôi phục không hợp lệ: " + Describe(after));
    }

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
                return $"CSDL đang được mở bởi tiến trình khác ({Path.GetFileName(file)}). Dừng ứng dụng (app_offline.htm hoặc dừng App Pool/dịch vụ) rồi chạy lại.";
            }
        }
        return null;
    }

    // ---------- Nhật ký ----------

    private static void AppendJournal(string directory, string file, DateTimeOffset now, string status, BackupKind kind, long size,
        string? sha, VerificationResult? v, TimeSpan elapsed, string? note)
    {
        var journal = Path.Combine(directory, JournalFileName);
        var header = File.Exists(journal) ? "" :
            "# Nhật ký sao lưu MSA (TASK-032). Cột: thời điểm\ttrạng thái\tloại\ttệp\tkích thước (B)\tSHA-256\tintegrity_check\tforeign_key_check\tmigration\tsố dòng\tthời gian (ms)\tghi chú\n";
        var line = string.Join('\t',
            now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture), status, KindName(kind), Path.GetFileName(file),
            size.ToString(CultureInfo.InvariantCulture), sha ?? "", v?.IntegrityCheck ?? "", v?.ForeignKeyViolations.ToString(CultureInfo.InvariantCulture) ?? "",
            v?.LastMigration ?? "", v?.CountsText ?? "", ((long)elapsed.TotalMilliseconds).ToString(CultureInfo.InvariantCulture),
            (note ?? "").Replace('\t', ' ').Replace('\n', ' '));
        File.AppendAllText(journal, header + line + "\n", new UTF8Encoding(false));
    }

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

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
    }

    private static string? Join(string? a, string b) => a is null ? b : a + " " + b;
}
