using Microsoft.Data.Sqlite;

namespace MSA.Analyzer.Tests.Task035;

/// <summary>
/// TASK-035: dựng CSDL <b>lược đồ cũ có dữ liệu</b> cho test migration. Từ TASK-035 entity <c>AnalysisStudy</c> và các run có cột mới
/// (<c>CreatedByUserId</c>, <c>ExecutedByUserId</c>…), nên dịch vụ hiện hành không ghi/đọc được trực tiếp trên lược đồ cũ. Cách làm: dựng dữ liệu
/// bằng dịch vụ hiện hành trên một CSDL tạm đủ lược đồ (nguồn), rồi chép sang CSDL đích (đã migrate tới migration cũ) <b>đúng các cột mà
/// lược đồ cũ có</b> (giao của hai lược đồ), bảng nào lược đồ cũ không có thì bỏ; dòng do migration gieo sẵn ở cả hai (vai trò) giữ bản đích. Kết quả là dữ liệu như phiên bản cũ đã ghi.
/// </summary>
internal static class LegacySchema
{
    public static async Task CopyIntersectingAsync(string sourceDatabasePath, SqliteConnection target)
    {
        if (target.State != System.Data.ConnectionState.Open) await target.OpenAsync();
        await Exec(target, "PRAGMA foreign_keys = OFF");
        await using (var attach = target.CreateCommand())
        {
            attach.CommandText = "ATTACH DATABASE $path AS seed";
            attach.Parameters.AddWithValue("$path", sourceDatabasePath);
            await attach.ExecuteNonQueryAsync();
        }
        try
        {
            var tables = await ListAsync(target, "SELECT name FROM main.sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name NOT LIKE '__EFMigrations%' ORDER BY name");
            var seedTables = (await ListAsync(target, "SELECT name FROM seed.sqlite_master WHERE type = 'table'")).ToHashSet(StringComparer.Ordinal);
            await using var transaction = target.BeginTransaction();
            foreach (var table in tables.Where(seedTables.Contains))
            {
                var columns = (await ListAsync(target, $"SELECT name FROM pragma_table_info('{table}', 'main') ORDER BY cid"))
                    .Intersect(await ListAsync(target, $"SELECT name FROM pragma_table_info('{table}', 'seed')"), StringComparer.Ordinal)
                    .Select(c => $"\"{c}\"").ToList();
                await using var copy = target.CreateCommand();
                copy.Transaction = transaction;
                // TASK-039: dòng gieo sẵn ở cả hai (cùng Id) bị loại trước khi chèn, vì trigger chỉ thêm của AuditEvents (DEV-FIX-035A) chặn cả
                // INSERT OR IGNORE trùng Id khi đích đã ở lược đồ có trigger đó.
                var notInTarget = columns.Contains("\"Id\"") ? $" WHERE \"Id\" NOT IN (SELECT \"Id\" FROM main.\"{table}\")" : "";
                copy.CommandText = $"INSERT OR IGNORE INTO main.\"{table}\" ({string.Join(", ", columns)}) SELECT {string.Join(", ", columns)} FROM seed.\"{table}\"{notInTarget}";
                await copy.ExecuteNonQueryAsync();
            }
            // TASK-039: lược đồ đích chưa có token dữ liệu phân tích thì phiên bản cũ đã lưu SnapshotToken = ConcurrencyToken lúc phân tích.
            // Run hiện hành ở nguồn (SnapshotToken = token phân tích hiệu lực) được chép như bản cũ đã ghi: SnapshotToken = ConcurrencyToken
            // hiện tại của Study. Run lịch sử giữ token riêng (vẫn là lịch sử). Không đổi gì khi đích đã có cột mới.
            var targetHasAnalysisToken = (await ListAsync(target,
                "SELECT name FROM pragma_table_info('AnalysisStudies', 'main') WHERE name = 'AnalysisDataToken'")).Count > 0;
            var seedHasAnalysisToken = (await ListAsync(target,
                "SELECT name FROM pragma_table_info('AnalysisStudies', 'seed') WHERE name = 'AnalysisDataToken'")).Count > 0;
            if (!targetHasAnalysisToken && seedHasAnalysisToken)
                foreach (var runs in new[] { "GrrAnalysisRuns", "ArrAnalysisRuns" }.Where(tables.Contains))
                {
                    await using var legacy = target.CreateCommand();
                    legacy.Transaction = transaction;
                    legacy.CommandText = $"""
                        UPDATE main."{runs}" SET "SnapshotToken" =
                            (SELECT s."ConcurrencyToken" FROM seed."AnalysisStudies" AS s WHERE s."Id" = main."{runs}"."StudyId")
                        WHERE EXISTS (SELECT 1 FROM seed."AnalysisStudies" AS s WHERE s."Id" = main."{runs}"."StudyId"
                            AND s."AnalysisDataToken" IS NOT NULL AND s."AnalysisDataTokenBase" = s."ConcurrencyToken"
                            AND s."AnalysisDataToken" = main."{runs}"."SnapshotToken")
                        """;
                    await legacy.ExecuteNonQueryAsync();
                }
            await transaction.CommitAsync();
        }
        finally
        {
            await Exec(target, "DETACH DATABASE seed");
            await Exec(target, "PRAGMA foreign_keys = ON");
        }
    }

    private static async Task Exec(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> ListAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var names = new List<string>();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }
}
