using System.Globalization;
using System.Text;
using MSA.Backup;

// TASK-032 (ADR-004 §4.7): MSA.Backup — sao lưu trực tuyến, kiểm tra, khôi phục CSDL SQLite của MSA Statistical Analyzer.
try { Console.OutputEncoding = new UTF8Encoding(false); }
catch (IOException) { }
return BackupCli.Run(args, Console.Out, Console.Error);

namespace MSA.Backup
{
    /// <summary>Dòng lệnh. Mã thoát: 0 đạt; 1 bản sao/CSDL không hợp lệ; 2 sai tham số; 3 lỗi khi chạy.</summary>
    public static class BackupCli
    {
        public const int Ok = 0, Invalid = 1, Usage = 2, Failed = 3;

        public const string Help = """
            MSA.Backup — sao lưu/khôi phục CSDL SQLite của MSA Statistical Analyzer (ADR-004 §4.7).

              backup  --database <tệp .db> --target <thư mục> [--kind intraday|daily|weekly|monthly|predeploy] [--keep N] [--checkpoint]
                      Sao lưu trực tuyến (ứng dụng không cần dừng), kiểm tra integrity_check/foreign_key_check, SHA-256,
                      ghi backup-log.txt, xoay vòng bản cùng loại. Mặc định --kind daily. --keep: số bản giữ lại
                      (intraday: số ngày). --checkpoint: PRAGMA wal_checkpoint(TRUNCATE) sau bản sao đêm.
              verify  --file <tệp>
                      Kiểm tra một bản sao hoặc CSDL.
              restore --backup <bản sao> --database <tệp .db> [--allow-missing-sha256]
                      Khôi phục khi ứng dụng ĐÃ DỪNG (từ chối nếu CSDL còn mở hoặc tệp <tên CSDL>.instance cho thấy ứng dụng còn chạy).
                      Bắt buộc có tệp <bản sao>.sha256 khớp; --allow-missing-sha256: cho phép thiếu tệp đó (in cảnh báo).
                      CSDL hiện tại được giữ trong _before_restore_<thời điểm>; lỗi giữa chừng thì hoàn tác về CSDL cũ.

            Mã thoát: 0 đạt; 1 không hợp lệ; 2 sai tham số; 3 lỗi khi chạy.
            """;

        public static int Run(string[] args, TextWriter output, TextWriter error)
        {
            if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            {
                output.WriteLine(Help);
                return args.Length == 0 ? Usage : Ok;
            }
            Dictionary<string, string?> options;
            try { options = ParseOptions(args.Skip(1).ToArray()); }
            catch (UsageException e) { return UsageError(error, e.Message); }
            var command = args[0].ToLowerInvariant();
            try
            {
                return command switch
                {
                    "backup" => Backup(options, output, error),
                    "verify" => Verify(options, output, error),
                    "restore" => Restore(options, output, error),
                    _ => UsageError(error, $"Lệnh không hợp lệ: {args[0]}")
                };
            }
            // DEV-FIX-040A (BUG-043): chỉ lỗi tham số của chính dòng lệnh (UsageException) mới là mã 2 kèm "--help"; ArgumentException phát sinh
            // lúc chạy (thư viện, hệ thống tệp) là lỗi khi chạy, mã 3.
            catch (UsageException e) { return UsageError(error, e.Message); }
            catch (UnauthorizedAccessException e)
            {
                error.WriteLine(OneLine($"LỖI: Tài khoản đang chạy công cụ không có quyền truy cập tệp/thư mục khi chạy lệnh {command} ({e.Message}). " +
                                "Cấp quyền Modify cho tài khoản này trên thư mục CSDL và thư mục sao lưu (backup-restore.md §2) rồi chạy lại."));
                return Failed;
            }
            catch (IOException e)
            {
                error.WriteLine(OneLine($"LỖI: Lỗi đọc/ghi tệp khi chạy lệnh {command} ({e.GetType().Name}: {e.Message}). " +
                                "Kiểm đường dẫn, dung lượng ổ đĩa và tệp đang bị mở rồi chạy lại."));
                return Failed;
            }
            catch (Exception e)
            {
                // DEV-FIX-040A (BUG-043): không để ngoại lệ thoát ra (stack trace tiếng Anh, mã 0xE0434352). Khôi phục: mọi lỗi sau khi đã chuyển tệp
                // đã được SqliteBackupTool.Restore hoàn tác và trả về kết quả; tới đây là lỗi trước khi đụng tới CSDL đích hoặc lỗi của sao lưu/kiểm tra.
                error.WriteLine(OneLine($"LỖI: Lỗi không mong đợi khi chạy lệnh {command} ({e.GetType().Name}: {e.Message}). " +
                                "Kiểm thư mục CSDL (không còn tệp .restoring; có thư mục _before_restore_* hay không) theo backup-restore.md §5 " +
                                "trước khi khởi động ứng dụng, rồi báo lại lỗi này kèm thông điệp trên."));
                return Failed;
            }
        }

        private static int Backup(Dictionary<string, string?> options, TextWriter output, TextWriter error)
        {
            Allow(options, "database", "target", "kind", "keep", "checkpoint");
            var kind = ParseKind(options.GetValueOrDefault("kind") ?? "daily");
            int? keep = null;
            if (options.GetValueOrDefault("keep") is { } rawKeep)
                keep = int.TryParse(rawKeep, NumberStyles.None, CultureInfo.InvariantCulture, out var k) && k > 0
                    ? k : throw new UsageException($"--keep '{rawKeep}' phải là số nguyên dương.");
            var result = SqliteBackupTool.Backup(Required(options, "database"), Required(options, "target"), kind, keep,
                options.ContainsKey("checkpoint"));
            if (!result.Success)
            {
                error.WriteLine(OneLine($"LỖI: {result.Error}"));
                return result.Verification is null ? Failed : Invalid;
            }
            output.WriteLine($"Đã sao lưu: {result.FilePath}");
            output.WriteLine($"Kích thước: {result.SizeBytes.ToString("N0", CultureInfo.GetCultureInfo("vi-VN"))} B; thời gian: {(long)result.Elapsed.TotalMilliseconds} ms");
            output.WriteLine($"SHA-256: {result.Sha256}");
            output.WriteLine($"Kiểm tra: {SqliteBackupTool.Describe(result.Verification!)}");
            foreach (var pruned in result.Pruned) output.WriteLine($"Đã xóa bản cũ: {pruned}");
            if (result.Checkpoint is { } c) output.WriteLine($"Checkpoint: busy={c.Busy}, log={c.LogFrames}, checkpointed={c.CheckpointedFrames}");
            if (result.Warning is not null) error.WriteLine(OneLine(result.Warning));
            return Ok;
        }

        private static int Verify(Dictionary<string, string?> options, TextWriter output, TextWriter error)
        {
            Allow(options, "file");
            var file = Required(options, "file");
            if (!File.Exists(file))
            {
                error.WriteLine(OneLine($"LỖI: Không thấy tệp: {Path.GetFullPath(file)}"));
                return Failed;
            }
            var result = SqliteBackupTool.Verify(file);
            output.WriteLine($"Tệp: {Path.GetFullPath(file)}");
            output.WriteLine($"SHA-256: {SqliteBackupTool.Sha256(file)}");
            output.WriteLine($"Kiểm tra: {SqliteBackupTool.Describe(result)}");
            output.WriteLine(result.IsValid ? "KẾT QUẢ: HỢP LỆ" : "KẾT QUẢ: KHÔNG HỢP LỆ");
            return result.IsValid ? Ok : Invalid;
        }

        private static int Restore(Dictionary<string, string?> options, TextWriter output, TextWriter error)
        {
            Allow(options, "backup", "database", SqliteBackupTool.AllowMissingShaOption);
            if (options.TryGetValue(SqliteBackupTool.AllowMissingShaOption, out var flag) && flag is not null)
                throw new UsageException($"--{SqliteBackupTool.AllowMissingShaOption} không nhận giá trị.");
            var result = SqliteBackupTool.Restore(Required(options, "backup"), Required(options, "database"),
                allowMissingSha256: options.ContainsKey(SqliteBackupTool.AllowMissingShaOption));
            if (result.Warning is not null) error.WriteLine(OneLine(result.Warning));
            if (!result.Success)
            {
                error.WriteLine(OneLine($"LỖI: {result.Error}"));
                return result.Verification is { IsValid: false } ? Invalid : Failed;
            }
            output.WriteLine($"Đã khôi phục vào: {Path.GetFullPath(options["database"]!)}");
            output.WriteLine($"SHA-256 bản sao: {result.Sha256}");
            if (result.PreviousFilesDirectory is not null) output.WriteLine($"CSDL trước khôi phục được giữ tại: {result.PreviousFilesDirectory}");
            output.WriteLine($"Kiểm tra: {SqliteBackupTool.Describe(result.Verification!)}");
            output.WriteLine("Khởi động lại ứng dụng và làm bước kiểm tra chức năng (backup-restore.md §5 bước 7).");
            return Ok;
        }

        private static Dictionary<string, string?> ParseOptions(string[] args)
        {
            var options = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal) || args[i].Length == 2)
                    throw new UsageException($"Tham số không hợp lệ: {args[i]}");
                var name = args[i][2..];
                string? value = null;
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) value = args[++i];
                if (!options.TryAdd(name, value)) throw new UsageException($"Tham số --{name} lặp lại.");
            }
            return options;
        }

        private static void Allow(Dictionary<string, string?> options, params string[] names)
        {
            foreach (var key in options.Keys)
                if (!names.Contains(key, StringComparer.OrdinalIgnoreCase)) throw new UsageException($"Tham số không hỗ trợ cho lệnh này: --{key}");
        }

        private static string Required(Dictionary<string, string?> options, string name) =>
            options.GetValueOrDefault(name) is { Length: > 0 } value ? value : throw new UsageException($"Thiếu --{name} <giá trị>.");

        private static BackupKind ParseKind(string value) => value.ToLowerInvariant() switch
        {
            "intraday" => BackupKind.Intraday,
            "daily" => BackupKind.Daily,
            "weekly" => BackupKind.Weekly,
            "monthly" => BackupKind.Monthly,
            "predeploy" => BackupKind.PreDeploy,
            _ => throw new UsageException($"--kind '{value}' không hợp lệ (intraday, daily, weekly, monthly, predeploy).")
        };

        /// <summary>DEV-FIX-040A (BUG-043): lỗi tham số dòng lệnh — tách khỏi <see cref="ArgumentException"/> phát sinh lúc chạy.</summary>
        private sealed class UsageException(string message) : Exception(message);

        private static int UsageError(TextWriter error, string message)
        {
            error.WriteLine(OneLine($"LỖI: {message}"));
            error.WriteLine("Chạy 'MSA.Backup --help' để xem cách dùng.");
            return Usage;
        }

        /// <summary>
        /// DEV-FIX-076 (QS-073-5, ADR-004 §4.7 mục 5 và 12(c)): mỗi thông điệp lỗi/cảnh báo là một dòng trên stderr — ký tự xuống dòng trong
        /// <c>e.Message</c> hay đường dẫn (ví dụ tên thư mục có xuống dòng) được thay bằng dấu cách, để log của Task Scheduler đọc được.
        /// </summary>
        internal static string OneLine(string text) =>
            text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');
    }
}
