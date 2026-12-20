using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Infrastructure.Data;
using MSA.Analyzer.Infrastructure.Data.WriteGate;
using MSA.Analyzer.Infrastructure.Services;
using MSA.Analyzer.Tests.DevFix031a;
using MSA.Analyzer.Tests.Task031;

namespace MSA.Analyzer.Tests.Task032;

/// <summary>
/// BUG-038 (TASK-032): Warning "Hết thời gian chờ cổng ghi" và <c>Snapshot().CurrentOperation</c> nêu đúng thao tác của người đang giữ cổng
/// (trước đây luôn "(không rõ)" vì <c>WriteGateLease.Operation</c> không được gán). Không đổi hành vi cổng hay thông điệp người dùng.
/// </summary>
public sealed class Bug038OperationNameTests
{
    /// <summary>
    /// Tái hiện đúng kịch bản BUG-038: kết nối ngoài ứng dụng giữ <c>BEGIN IMMEDIATE</c>; <c>GrrWorksheetService.SaveAsync</c> lấy cổng rồi chờ khóa
    /// SQLite; một thao tác ghi khác hết thời gian chờ cổng → Warning nêu <c>GrrWorksheetService.SaveAsync</c>.
    /// </summary>
    [Fact]
    public async Task GateTimeoutWarning_NamesHoldingOperation_GrrWorksheetSave()
    {
        await using var database = await GateDb.CreateAsync(timeout: TimeSpan.FromMilliseconds(400), defaultTimeoutSeconds: 30);
        Guid id;
        Guid token;
        await using (var seed = database.Context())
        {
            id = await new StudyService(seed).CreateAsync(Task031Db.GrrRequest("B038-GRR"));
            var (study, _) = await new GrrWorksheetService(seed).LoadAsync(id);
            token = study.ConcurrencyToken;
        }

        await using var outsider = new SqliteConnection(database.ConnectionString);
        await outsider.OpenAsync();
        var outside = (SqliteTransaction)await outsider.BeginTransactionAsync(); // BEGIN IMMEDIATE ngoài cổng
        var save = OtherUser.Start(async () =>
        {
            await using var c = database.Context();
            var service = new GrrWorksheetService(c);
            var (_, rows) = await service.LoadAsync(id);
            await service.SaveAsync(id, token, rows.Select((r, i) => r with { Measurement = Task031Db.Benchmark[i] }).ToList());
        });
        await WaitUntilAsync(() => database.Gate.Snapshot().IsHeld);
        Assert.Equal("GrrWorksheetService.SaveAsync", database.Gate.Snapshot().CurrentOperation);

        await using (var c = database.Context())
            await Assert.ThrowsAsync<WriteGateTimeoutException>(() => new StudyService(c).CreateAsync(Task031Db.GrrRequest("B038-NEW")));

        outside.Rollback();
        await save;
        var warning = Assert.Single(database.Logs.Entries, e => e.Message.Contains("Hết thời gian chờ cổng ghi"));
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("bởi GrrWorksheetService.SaveAsync. Không ghi gì.", warning.Message);
        Assert.DoesNotContain(SqliteWriteGateInterceptor.UnknownOperation, warning.Message);
        database.AssertGateFree();
        Assert.Null(database.Gate.Snapshot().CurrentOperation);
    }

    /// <summary>Lần giữ được cấp từ hàng đợi (nhả cổng trao cho người đầu hàng) cũng mang tên thao tác của người chờ đó.</summary>
    [Fact]
    public async Task OperationName_IsCarriedThroughQueueHandOff()
    {
        await using var database = await GateDb.CreateAsync(timeout: TimeSpan.FromSeconds(15));
        var firstHolds = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondHolds = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = OtherUser.Start(() => FirstWriterAsync(database, firstHolds, releaseFirst.Task));
        await firstHolds.Task;
        Assert.Equal($"{nameof(Bug038OperationNameTests)}.{nameof(FirstWriterAsync)}", database.Gate.Snapshot().CurrentOperation);

        var second = OtherUser.Start(() => SecondWriterAsync(database, secondHolds, releaseSecond.Task));
        await WaitUntilAsync(() => database.Gate.Snapshot().Waiting == 1);
        // Người chờ chưa giữ cổng: tên hiện vẫn là của người đang giữ.
        Assert.Equal($"{nameof(Bug038OperationNameTests)}.{nameof(FirstWriterAsync)}", database.Gate.Snapshot().CurrentOperation);

        releaseFirst.SetResult();
        await first;
        await secondHolds.Task;
        var snapshot = database.Gate.Snapshot();
        Assert.True(snapshot.IsHeld);
        Assert.Equal($"{nameof(Bug038OperationNameTests)}.{nameof(SecondWriterAsync)}", snapshot.CurrentOperation);

        releaseSecond.SetResult();
        await second;
        database.AssertGateFree();
    }

    /// <summary>Warning giữ cổng lâu vẫn nêu tên thao tác (nay lấy từ lần giữ, không tính lại lúc nhả).</summary>
    [Fact]
    public async Task HoldWarning_StillNamesOperation()
    {
        await using var database = await GateDb.CreateAsync(holdWarning: TimeSpan.FromMilliseconds(50));
        var holds = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Đếm thời gian giữ từ lúc đã có cổng (không phải từ lúc gọi), để máy bận không làm thời gian giữ ngắn hơn ngưỡng 50 ms.
        var release = holds.Task.ContinueWith(_ => Task.Delay(200), TaskScheduler.Default).Unwrap();
        await FirstWriterAsync(database, holds, release);
        // MigrateAsync khi tạo CSDL cũng đi qua cổng và có thể vượt 50 ms trên máy bận → lọc đúng cảnh báo của lần ghi trong test.
        var expected = $"thao tác {nameof(Bug038OperationNameTests)}.{nameof(FirstWriterAsync)}, kết thúc qua commit";
        Assert.Single(database.Logs.Entries, e => e.Message.Contains("Giữ cổng ghi") && e.Message.Contains(expected));
    }

    private static async Task FirstWriterAsync(GateDb database, TaskCompletionSource holds, Task release)
    {
        await using var context = database.Context();
        await using var transaction = await context.BeginWriteTransactionAsync();
        holds.SetResult();
        await release;
        await transaction.CommitAsync();
    }

    private static async Task SecondWriterAsync(GateDb database, TaskCompletionSource holds, Task release)
    {
        await using var context = database.Context();
        await using var transaction = await context.BeginWriteTransactionAsync();
        holds.SetResult();
        await release;
        await transaction.CommitAsync();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Hết thời gian chờ điều kiện.");
            await Task.Delay(10);
        }
    }
}
