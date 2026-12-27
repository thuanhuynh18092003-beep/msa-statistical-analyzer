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
    /// <summary>DEV-FIX-063 (BUG-065): hạn của người chờ trong ca FIFO (chỉ trong test; hạn cổng của sản phẩm không đổi).</summary>
    private static readonly TimeSpan WaiterTimeout = TimeSpan.FromMinutes(10);
    /// <summary>DEV-FIX-063 (BUG-065): hạn của toàn ca FIFO sau khi nhả người giữ đầu.</summary>
    private static readonly TimeSpan FifoDeadline = TimeSpan.FromMinutes(5);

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

    /// <summary>
    /// Xin cổng trên một luồng riêng mới (không thuộc thread pool, không kế thừa ngữ cảnh thực thi: luồng logic khác như một request khác).
    /// Phần đồng bộ của <see cref="SqliteWriteGate.AcquireAsync"/> (cấp ngay hoặc vào hàng) đã xong khi phương thức trả về.
    /// </summary>
    private static Task<WriteGateLease> AcquireOnOwnThread(SqliteWriteGate gate, TimeSpan timeout)
    {
        Task<WriteGateLease>? pending = null;
        Exception? error = null;
        Thread thread;
        using (ExecutionContext.SuppressFlow())
        {
            thread = new Thread(() =>
            {
                try { pending = gate.AcquireAsync(timeout, default); }
                catch (Exception e) { error = e; }
            }) { IsBackground = true, Name = "fifo-waiter" };
            thread.Start();
        }
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "Luồng xin cổng không trả về.");
        if (error is not null) throw new InvalidOperationException("Xin cổng lỗi trên luồng riêng.", error);
        return pending!;
    }

    /// <summary>
    /// DEV-FIX-063 (BUG-065): hàng đợi được dựng trên luồng riêng, mỗi người chờ vào hàng xong (đồng bộ) mới tới người kế tiếp,
    /// nên thời gian chuẩn bị không phụ thuộc độ trễ thread pool và thứ tự đến được xác định mà không cần thăm dò.
    /// Người chờ có hạn rất dài (<see cref="WaiterTimeout"/>, chỉ trong test): sau khi nhả, mỗi lần trao cổng cần một lượt thread pool,
    /// nên khi pool bị chiếm người chờ cuối có thể chờ lâu hơn 30 s mà cổng vẫn đúng. Toàn ca có hạn <see cref="FifoDeadline"/> để không treo.
    /// </summary>
    [Theory]
    [InlineData(50)]
    [InlineData(120)]
    public async Task Waiters_AreGrantedInArrivalOrder(int waiters)
    {
        var gate = new SqliteWriteGate("unit:fifo");
        var first = await AcquireOnOwnThread(gate, Long);
        Assert.True(gate.Snapshot().IsHeld);
        var order = new List<int>();
        var tasks = new List<Task>();
        for (var i = 0; i < waiters; i++)
        {
            var index = i;
            var pending = AcquireOnOwnThread(gate, WaiterTimeout);
            // Phần tử đã vào hàng khi luồng riêng trả về: người kế tiếp chỉ đến sau đó, thứ tự đến được xác định.
            Assert.False(pending.IsCompleted, $"Người chờ {index} được cấp cổng khi cổng đang bị giữ.");
            Assert.Equal(index + 1, gate.Snapshot().Waiting);
            // Ghi thứ tự rồi nhả ngay trong continuation (chạy đồng bộ khi được cấp): mỗi lần trao cổng chỉ cần một lượt thread pool
            // (phần tiếp theo của AcquireAsync). Cổng trao cho người kế tiếp bằng TrySetResult (continuation bất đồng bộ), không lồng ngăn xếp.
            tasks.Add(pending.ContinueWith(t =>
            {
                using var lease = t.GetAwaiter().GetResult();
                lock (order) order.Add(index);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));
        }
        Assert.Equal(waiters, gate.Snapshot().Waiting);
        first.Release();
        await Task.WhenAll(tasks).WaitAsync(FifoDeadline);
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

    /// <summary>
    /// DEV-FIX-076 (BUG-078): trước đây vòng thăm dò <c>Waiting == 2</c> (Task.Delay trên thread pool) chờ một trạng thái chỉ tồn tại 150 ms; khi pool bị
    /// chiếm, waiter b đã hết hạn trước lần thăm dò kế tiếp và test hết hạn chờ. Nay mỗi người chờ vào hàng trên luồng riêng (đồng bộ, không thăm dò).
    /// Mọi khẳng định đúng dù b hết hạn trước hay sau khi c vào hàng; lượt chỉ được tính là "gỡ phần tử giữa hàng" khi ảnh chụp ngay sau khi c vào
    /// hàng thấy cả ba (a, b, c). Nếu b đã hết hạn trước đó (máy quá tải), thử lại với hạn dài hơn — hạn của cổng trong sản phẩm không đổi.
    /// </summary>
    [Fact]
    public async Task Timeout_RemovesOnlyThatWaiter_OthersKeepOrder()
    {
        TimeSpan[] timeouts = [TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)];
        var middleRemoved = false;
        for (var attempt = 0; attempt < timeouts.Length && !middleRemoved; attempt++)
        {
            var timeout = timeouts[attempt];
            var gate = new SqliteWriteGate("unit:timeout:" + attempt);
            var holder = await AcquireOnOwnThread(gate, Long);
            var a = AcquireOnOwnThread(gate, Long);
            Assert.Equal(1, gate.Snapshot().Waiting);
            var b = AcquireOnOwnThread(gate, timeout);
            var c = AcquireOnOwnThread(gate, Long);
            // a, b, c đã vào hàng theo thứ tự này (mỗi lần xin trả về sau khi phần tử đã vào hàng). b có thể đã hết hạn nếu máy quá tải.
            middleRemoved = gate.Snapshot().Waiting == 3;

            var error = await Assert.ThrowsAsync<WriteGateTimeoutException>(() => b);
            Assert.Equal(WriteGateTimeoutException.BusyMessage, error.Message);
            Assert.Equal(timeout, error.Timeout);
            Assert.Equal(2, gate.Snapshot().Waiting);
            Assert.Equal(1, gate.Snapshot().Timeouts);

            holder.Release();
            var leaseA = await a.WaitAsync(FifoDeadline);
            Assert.False(c.IsCompleted);
            leaseA.Release();
            (await c.WaitAsync(FifoDeadline)).Release();
            var s = gate.Snapshot();
            Assert.Equal((false, 0, 1), (s.IsHeld, s.Waiting, s.Timeouts));
        }
        Assert.True(middleRemoved, "Không lượt nào thấy b hết hạn khi còn ở giữa hàng (a, b, c), kể cả với hạn 30 s.");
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
