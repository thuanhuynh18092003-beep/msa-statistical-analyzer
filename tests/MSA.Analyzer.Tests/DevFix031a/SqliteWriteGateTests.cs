using MSA.Analyzer.Infrastructure.Data.WriteGate;

namespace MSA.Analyzer.Tests.DevFix031a;

/// <summary>
/// DEV-FIX-031A, ADR-003 §9.9: test đơn vị cổng ghi FIFO (<see cref="SqliteWriteGate"/>): thứ tự đến với ≥ 50 người chờ,
/// không chen ngang khi nhả, hết thời gian/hủy gỡ đúng phần tử (không "chỗ ma"), lấy lồng bị từ chối ngay, nhả đúng một lần,
/// cấu hình sai nêu tên khóa.
/// </summary>
public sealed class SqliteWriteGateTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    /// <summary>Xin cổng từ một luồng logic mới (như một request khác).</summary>
    private static Task<WriteGateLease> AcquireOther(SqliteWriteGate gate, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        using (ExecutionContext.SuppressFlow())
            return Task.Run(() => gate.AcquireAsync(timeout ?? Long, ct));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        // DEV-FIX-035A (BUG-052): chờ điều kiện có hạn mức theo thời gian thật (60 s) thay vì 500 vòng × Delay(10).
        var deadline = Environment.TickCount64 + 60_000;
        while (!condition() && Environment.TickCount64 < deadline) await Task.Delay(10);
        Assert.True(condition());
    }

    [Theory]
    [InlineData(50)]
    [InlineData(120)]
    public async Task Waiters_AreGrantedInArrivalOrder(int waiters)
    {
        var gate = new SqliteWriteGate("unit:fifo");
        var first = await AcquireOther(gate);
        var order = new List<int>();
        var tasks = new List<Task>();
        for (var i = 0; i < waiters; i++)
        {
            var index = i;
            var pending = AcquireOther(gate);
            // Đợi phần tử vào hàng rồi mới cho người kế tiếp đến: thứ tự đến được xác định.
            await WaitUntilAsync(() => gate.Snapshot().Waiting == index + 1);
            tasks.Add(pending.ContinueWith(async t =>
            {
                using var lease = await t;
                lock (order) order.Add(index);
                await Task.Yield();
            }, TaskScheduler.Default).Unwrap());
        }
        Assert.Equal(waiters, gate.Snapshot().Waiting);
        first.Release();
        await Task.WhenAll(tasks);
        Assert.Equal(Enumerable.Range(0, waiters), order);
        var s = gate.Snapshot();
        Assert.False(s.IsHeld);
        Assert.Equal(0, s.Waiting);
        Assert.Equal(waiters + 1, s.Acquired);
        Assert.Equal(waiters, s.MaxQueue);
    }

    [Fact]
    public async Task Release_HandsGateToHeadOfQueue_NewcomerCannotBarge()
    {
        var gate = new SqliteWriteGate("unit:barge");
        var holder = await AcquireOther(gate);
        var queued = AcquireOther(gate);
        await WaitUntilAsync(() => gate.Snapshot().Waiting == 1);
        holder.Release();
        // Người đến sau lúc nhả không được chen trước người đã xếp hàng.
        var newcomer = AcquireOther(gate);
        var granted = await queued;
        Assert.False(newcomer.IsCompleted);
        Assert.True(gate.Snapshot().IsHeld);
        granted.Release();
        (await newcomer).Release();
        Assert.False(gate.Snapshot().IsHeld);
    }

    [Fact]
    public async Task Timeout_RemovesOnlyThatWaiter_OthersKeepOrder()
    {
        var gate = new SqliteWriteGate("unit:timeout");
        var holder = await AcquireOther(gate);
        var a = AcquireOther(gate);
        await WaitUntilAsync(() => gate.Snapshot().Waiting == 1);
        var b = AcquireOther(gate, TimeSpan.FromMilliseconds(150));
        await WaitUntilAsync(() => gate.Snapshot().Waiting == 2);
        var c = AcquireOther(gate);
        await WaitUntilAsync(() => gate.Snapshot().Waiting == 3);

        var error = await Assert.ThrowsAsync<WriteGateTimeoutException>(() => b);
        Assert.Equal(WriteGateTimeoutException.BusyMessage, error.Message);
        Assert.Equal(TimeSpan.FromMilliseconds(150), error.Timeout);
        Assert.Equal(2, gate.Snapshot().Waiting);
        Assert.Equal(1, gate.Snapshot().Timeouts);

        holder.Release();
        var leaseA = await a;
        Assert.False(c.IsCompleted);
        leaseA.Release();
        (await c).Release();
        var s = gate.Snapshot();
        Assert.Equal((false, 0), (s.IsHeld, s.Waiting));
    }

    [Fact]
    public async Task CancelWhileWaiting_LeavesNoGhostSlot()
    {
        var gate = new SqliteWriteGate("unit:cancel");
        var holder = await AcquireOther(gate);
        using var cts = new CancellationTokenSource();
        var canceled = AcquireOther(gate, ct: cts.Token);
        await WaitUntilAsync(() => gate.Snapshot().Waiting == 1);
        var next = AcquireOther(gate);
        await WaitUntilAsync(() => gate.Snapshot().Waiting == 2);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
        Assert.Equal(1, gate.Snapshot().Waiting);
        Assert.Equal(1, gate.Snapshot().Canceled);
        holder.Release();
        // Không có "chỗ ma": người kế tiếp nhận cổng ngay.
        var lease = await next.WaitAsync(TimeSpan.FromSeconds(5));
        lease.Release();
        Assert.False(gate.Snapshot().IsHeld);
        // Lần xin kế tiếp được ngay (không chờ).
        var again = gate.AcquireAsync(Long, default);
        Assert.True(again.IsCompletedSuccessfully);
        (await again).Release();
    }

    [Fact]
    public async Task AlreadyCanceledToken_DoesNotQueue()
    {
        var gate = new SqliteWriteGate("unit:precanceled");
        var holder = await AcquireOther(gate);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.AcquireAsync(Long, new CancellationToken(true)));
        Assert.Equal(0, gate.Snapshot().Waiting);
        holder.Release();
    }

    [Fact]
    public async Task NestedAcquire_InSameLogicalFlow_ThrowsImmediately()
    {
        var gate = new SqliteWriteGate("unit:nested");
        await Task.Run(async () =>
        {
            using var lease = await gate.AcquireAsync(Long, default);
            var started = System.Diagnostics.Stopwatch.StartNew();
            var error = Assert.Throws<InvalidOperationException>(() => { _ = gate.AcquireAsync(Long, default); });
            Assert.Equal(SqliteWriteGate.NestedMessage, error.Message);
            Assert.True(started.Elapsed < TimeSpan.FromSeconds(1));
            Assert.Equal(1, gate.Snapshot().NestedRejected);
            Assert.Equal(0, gate.Snapshot().Waiting);
        });
        Assert.False(gate.Snapshot().IsHeld);
        // Sau khi nhả, cùng luồng xin lại bình thường.
        await Task.Run(async () => (await gate.AcquireAsync(Long, default)).Release());
    }

    [Fact]
    public async Task Release_IsEffectiveOnlyOnce_AndDoesNotFreeNextHolder()
    {
        var gate = new SqliteWriteGate("unit:once");
        var first = await AcquireOther(gate);
        var second = AcquireOther(gate);
        await WaitUntilAsync(() => gate.Snapshot().Waiting == 1);
        Assert.True(first.Release());
        var lease2 = await second;
        Assert.False(first.Release());
        first.Dispose();
        Assert.True(gate.Snapshot().IsHeld);
        var third = AcquireOther(gate);
        await Task.Delay(100);
        Assert.False(third.IsCompleted);
        lease2.Dispose();
        (await third).Release();
        Assert.False(gate.Snapshot().IsHeld);
    }

    [Fact]
    public async Task GateRelease_OfStaleLease_IsRejected_EvenBypassingLeaseFlag()
    {
        // Lớp bảo vệ của chính cổng (không dựa vào cờ đã-nhả của lease): chỉ lease đang giữ mới nhả được cổng.
        var gate = new SqliteWriteGate("unit:stale");
        var first = await AcquireOther(gate);
        Assert.True(first.Release());
        var second = await AcquireOther(gate);
        var third = AcquireOther(gate);
        await WaitUntilAsync(() => gate.Snapshot().Waiting == 1);

        Assert.False(gate.Release(first));
        Assert.True(gate.Snapshot().IsHeld);
        Assert.Equal(1, gate.Snapshot().Waiting);
        Assert.False(third.IsCompleted);

        Assert.True(second.Release());
        (await third).Release();
        Assert.False(gate.Snapshot().IsHeld);
    }

    [Fact]
    public async Task RunAsync_ReleasesOnSuccessAndOnException()
    {
        var gate = new SqliteWriteGate("unit:run");
        Assert.Equal(7, await Task.Run(() => gate.RunAsync(_ => Task.FromResult(7), Long, default)));
        Assert.False(gate.Snapshot().IsHeld);
        await Assert.ThrowsAsync<InvalidDataException>(() => Task.Run(() =>
            gate.RunAsync<int>(_ => throw new InvalidDataException(), Long, default)));
        Assert.False(gate.Snapshot().IsHeld);
        Assert.Equal(2, gate.Snapshot().Acquired);
    }

    // ---------- Cấu hình (ADR-003 §4.5.4) ----------

    [Fact]
    public void Options_Defaults()
    {
        var options = SqliteWriteGateOptions.Read(_ => null, "Production");
        Assert.True(options.Enabled);
        Assert.Equal(TimeSpan.FromSeconds(15), options.Timeout);
        Assert.Equal(TimeSpan.FromMilliseconds(1000), options.HoldWarning);
        Assert.Equal(TimeSpan.FromMilliseconds(200), options.OutsideLockWarning);
        Assert.False(options.GuardThrows);
        Assert.True(SqliteWriteGateOptions.Read(_ => null, "Development").GuardThrows);
        Assert.True(SqliteWriteGateOptions.Read(_ => null, "Testing").GuardThrows);
        Assert.False(SqliteWriteGateOptions.Read(_ => null, "Staging").GuardThrows);
    }

    [Fact]
    public void Options_ReadValidValues()
    {
        var values = new Dictionary<string, string>
        {
            [SqliteWriteGateOptions.EnabledKey] = "False", [SqliteWriteGateOptions.TimeoutKey] = "3",
            [SqliteWriteGateOptions.HoldWarningKey] = "250", [SqliteWriteGateOptions.GuardKey] = "throw"
        };
        var options = SqliteWriteGateOptions.Read(values.GetValueOrDefault, "Production");
        Assert.Equal((false, TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(250), true),
            (options.Enabled, options.Timeout, options.HoldWarning, options.GuardThrows));
        Assert.False(SqliteWriteGateOptions.Read(k => k == SqliteWriteGateOptions.GuardKey ? "Log" : null, "Development").GuardThrows);
    }

    [Theory]
    [InlineData(SqliteWriteGateOptions.EnabledKey, "co")]
    [InlineData(SqliteWriteGateOptions.TimeoutKey, "0")]
    [InlineData(SqliteWriteGateOptions.TimeoutKey, "-5")]
    [InlineData(SqliteWriteGateOptions.TimeoutKey, "1.5")]
    [InlineData(SqliteWriteGateOptions.TimeoutKey, "abc")]
    [InlineData(SqliteWriteGateOptions.HoldWarningKey, "0")]
    [InlineData(SqliteWriteGateOptions.HoldWarningKey, "99999999999")]
    [InlineData(SqliteWriteGateOptions.GuardKey, "Ignore")]
    public void Options_InvalidValue_FailsNamingTheKey(string key, string value)
    {
        var error = Assert.Throws<InvalidOperationException>(() => SqliteWriteGateOptions.Read(k => k == key ? value : null, "Production"));
        Assert.Contains($"'{key}'", error.Message);
        Assert.Contains($"'{value}'", error.Message);
        Assert.Contains("không hợp lệ", error.Message);
    }
}
