using System.Diagnostics;

namespace MSA.Analyzer.Infrastructure.Data.WriteGate;

/// <summary>
/// ADR-003 §4.5.3(1): cổng ghi một chỗ cho một tệp SQLite trong tiến trình, cấp theo <b>thứ tự đến (FIFO)</b>.
/// Hàng đợi tường minh (<see cref="LinkedList{T}"/> dưới <c>lock</c>); nhả cổng thì trao thẳng cho người đứng đầu hàng,
/// yêu cầu mới không chen ngang được. Không dùng <see cref="SemaphoreSlim"/> vì .NET không cam kết thứ tự của nó.
/// Hết thời gian chờ hoặc bị hủy thì gỡ đúng phần tử đó khỏi hàng (không để lại "chỗ ma").
/// </summary>
internal sealed class SqliteWriteGate(string key)
{
    public const string NestedMessage =
        "Lấy cổng ghi lồng nhau trong cùng một luồng xử lý (hai giao dịch ghi trên hai DbContext lồng nhau, ADR-003 §4.5.5). " +
        "Đây là lỗi lập trình: luồng đang giữ cổng sẽ tự chờ chính nó.";

    private readonly object sync = new();
    private readonly LinkedList<Waiter> queue = new();
    private WriteGateLease? holder;
    private long nextLeaseId;
    private long acquired, timeouts, cancellations, nestedRejected, outsideLockWarnings, guardViolations, holdWarnings;
    private long totalWaitTicks, maxWaitTicks, maxHoldTicks;
    private int maxQueue;

    /// <summary>Đường dẫn tuyệt đối của tệp CSDL (hoặc khóa riêng của CSDL bộ nhớ).</summary>
    public string Key { get; } = key;

    /// <summary>
    /// Xin cổng cho mã gọi trực tiếp (API phụ §4.5.3(3)). Phương thức <b>không async</b>: đánh dấu luồng logic của nơi gọi,
    /// nên cùng luồng đó xin lần nữa khi còn giữ cổng thì nhận <see cref="InvalidOperationException"/> ngay.
    /// </summary>
    public Task<WriteGateLease> AcquireAsync(TimeSpan timeout, CancellationToken ct) =>
        AcquireCoreAsync(WriteGateFlow.Enter(), owner: null, timeout, ct);

    /// <summary>Chạy <paramref name="write"/> khi giữ cổng; luôn nhả cổng khi xong (kể cả lỗi/hủy). Hiện không có nơi dùng (§4.5.3(3)).</summary>
    public Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> write, TimeSpan timeout, CancellationToken ct)
    {
        var pending = AcquireAsync(timeout, ct);
        return Run(pending);

        async Task<T> Run(Task<WriteGateLease> acquiring)
        {
            using var lease = await acquiring.ConfigureAwait(false);
            return await write(ct).ConfigureAwait(false);
        }
    }

    /// <param name="flow">Luồng logic của người xin (để phát hiện lấy lồng); null nếu không xác định.</param>
    /// <param name="owner">Chủ của lần giữ (kết nối CSDL); cùng chủ không bị coi là lồng.</param>
    /// <param name="operation">BUG-038: tên thao tác của người xin, gắn vào lần giữ ngay khi cấp (dưới khóa), để <see cref="Snapshot"/> đọc được.</param>
    internal Task<WriteGateLease> AcquireCoreAsync(WriteGateFlow? flow, object? owner, TimeSpan timeout, CancellationToken ct,
        string? operation = null)
    {
        if (flow is not null && flow.HoldsOther(this, owner))
        {
            Interlocked.Increment(ref nestedRejected);
            throw new InvalidOperationException(NestedMessage);
        }
        ct.ThrowIfCancellationRequested();
        Waiter waiter;
        lock (sync)
        {
            if (holder is null && queue.Count == 0)
            {
                holder = NewLease(flow, owner, 0, operation);
                return Task.FromResult(holder);
            }
            waiter = new Waiter(this, flow, owner, timeout, Stopwatch.GetTimestamp(), operation);
            waiter.Node = queue.AddLast(waiter);
            if (queue.Count > maxQueue) maxQueue = queue.Count;
        }
        return WaitAsync(waiter, ct);
    }

    private static async Task<WriteGateLease> WaitAsync(Waiter waiter, CancellationToken ct)
    {
        using var timer = new CancellationTokenSource(waiter.Timeout);
        await using var onTimeout = timer.Token.UnsafeRegister(static state => ((Waiter)state!).Abandon(canceled: false, default), waiter);
        await using var onCancel = ct.UnsafeRegister(static (state, token) => ((Waiter)state!).Abandon(canceled: true, token), waiter);
        return await waiter.Completion.Task.ConfigureAwait(false);
    }

    /// <summary>Nhả cổng của <paramref name="lease"/> (chỉ khi nó đang giữ) và trao ngay cho người đầu hàng.</summary>
    internal bool Release(WriteGateLease lease)
    {
        Waiter? next = null;
        WriteGateLease? granted = null;
        lock (sync)
        {
            if (!ReferenceEquals(holder, lease)) return false;
            var held = Stopwatch.GetTimestamp() - lease.AcquiredTimestamp;
            if (held > maxHoldTicks) maxHoldTicks = held;
            if (queue.First is { } first)
            {
                queue.RemoveFirst();
                next = first.Value;
                var waited = Stopwatch.GetTimestamp() - next.Enqueued;
                totalWaitTicks += waited;
                if (waited > maxWaitTicks) maxWaitTicks = waited;
                holder = granted = NewLease(next.Flow, next.Owner, waited, next.Operation);
            }
            else holder = null;
        }
        next?.Completion.TrySetResult(granted!);
        return true;
    }

    private WriteGateLease NewLease(WriteGateFlow? flow, object? owner, long waitedTicks, string? operation)
    {
        acquired++;
        var lease = new WriteGateLease(this, ++nextLeaseId, flow, owner, waitedTicks) { Operation = operation };
        flow?.Add(lease);
        return lease;
    }

    private void Abandon(Waiter waiter, bool canceled, CancellationToken token)
    {
        lock (sync)
        {
            // Đã được cấp (bị gỡ khỏi hàng dưới lock) thì người chờ nhận cổng; không làm gì thêm.
            if (waiter.Node?.List is null) return;
            queue.Remove(waiter.Node);
            if (canceled) cancellations++;
            else timeouts++;
        }
        if (canceled) waiter.Completion.TrySetCanceled(token);
        else waiter.Completion.TrySetException(new WriteGateTimeoutException(waiter.Timeout));
    }

    internal void RecordOutsideLock() => Interlocked.Increment(ref outsideLockWarnings);
    internal void RecordGuardViolation() => Interlocked.Increment(ref guardViolations);
    internal void RecordHoldWarning() => Interlocked.Increment(ref holdWarnings);

    /// <summary>Số liệu cho log/health check (ADR-004).</summary>
    public SqliteWriteGateSnapshot Snapshot()
    {
        lock (sync)
        {
            var now = Stopwatch.GetTimestamp();
            return new(Key, queue.Count, holder is not null,
                holder is null ? TimeSpan.Zero : Stopwatch.GetElapsedTime(holder.AcquiredTimestamp, now),
                holder?.Operation, acquired, timeouts, cancellations, Interlocked.Read(ref nestedRejected),
                Interlocked.Read(ref outsideLockWarnings), Interlocked.Read(ref guardViolations), Interlocked.Read(ref holdWarnings),
                maxQueue, TimeSpan.FromTicks(Ticks(maxWaitTicks)), TimeSpan.FromTicks(Ticks(totalWaitTicks)),
                TimeSpan.FromTicks(Ticks(maxHoldTicks)));
        }
    }

    private static long Ticks(long stopwatchTicks) => (long)(stopwatchTicks * ((double)TimeSpan.TicksPerSecond / Stopwatch.Frequency));

    private sealed class Waiter(SqliteWriteGate gate, WriteGateFlow? flow, object? owner, TimeSpan timeout, long enqueued, string? operation)
    {
        public SqliteWriteGate Gate { get; } = gate;
        public WriteGateFlow? Flow { get; } = flow;
        public object? Owner { get; } = owner;
        public TimeSpan Timeout { get; } = timeout;
        public long Enqueued { get; } = enqueued;
        public string? Operation { get; } = operation;
        public LinkedListNode<Waiter>? Node { get; set; }
        public TaskCompletionSource<WriteGateLease> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Abandon(bool canceled, CancellationToken token) => Gate.Abandon(this, canceled, token);
    }
}

/// <summary>Một lần giữ cổng. Nhả đúng một lần (<see cref="Release"/> hoặc <see cref="Dispose"/>).</summary>
internal sealed class WriteGateLease(SqliteWriteGate gate, long id, WriteGateFlow? flow, object? owner, long waitedTicks) : IDisposable
{
    private int released;

    public SqliteWriteGate Gate { get; } = gate;
    public long Id { get; } = id;
    public WriteGateFlow? Flow { get; } = flow;
    public object? Owner { get; } = owner;
    public long AcquiredTimestamp { get; } = Stopwatch.GetTimestamp();
    public TimeSpan Waited { get; } = TimeSpan.FromTicks((long)(waitedTicks * ((double)TimeSpan.TicksPerSecond / Stopwatch.Frequency)));
    public string? Operation { get; set; }
    public bool IsReleased => Volatile.Read(ref released) != 0;
    public TimeSpan Held => Stopwatch.GetElapsedTime(AcquiredTimestamp);

    /// <summary>Nhả cổng; <c>false</c> nếu đã nhả trước đó (không ảnh hưởng người giữ kế tiếp).</summary>
    public bool Release()
    {
        if (Interlocked.Exchange(ref released, 1) != 0) return false;
        Flow?.Remove(this);
        return Gate.Release(this);
    }

    public void Dispose() => Release();
}

/// <summary>
/// Luồng logic đang giữ cổng (ADR-003 §4.5.3(1), phát hiện lấy lồng). Giá trị <see cref="AsyncLocal{T}"/> chỉ lan xuống các lời gọi con,
/// nên <see cref="Enter"/> phải được gọi từ phương thức <b>không async</b> ngay tại nơi mở giao dịch/SaveChanges
/// (<c>AnalyzerDbContext.BeginWriteTransactionAsync</c>, <c>SaveChangesAsync</c>, <see cref="SqliteWriteGate.AcquireAsync"/>).
/// Giới hạn đã biết: hai thao tác ghi chạy song song mà không <c>await</c> từ cùng một khung phương thức bị coi là cùng luồng.
/// </summary>
internal sealed class WriteGateFlow
{
    private static readonly AsyncLocal<WriteGateFlow?> CurrentFlow = new();
    private readonly List<WriteGateLease> held = [];

    public static WriteGateFlow? Current => CurrentFlow.Value;

    /// <summary>Đánh dấu luồng của nơi gọi; giữ nguyên dấu hiện có nếu luồng đang giữ cổng.</summary>
    public static WriteGateFlow Enter()
    {
        var flow = CurrentFlow.Value;
        if (flow is null || !flow.HoldsAny)
        {
            flow = new WriteGateFlow();
            CurrentFlow.Value = flow;
        }
        return flow;
    }

    public bool HoldsAny { get { lock (held) return held.Count > 0; } }

    /// <summary>Luồng đang giữ <paramref name="gate"/> qua một chủ khác <paramref name="owner"/> (null: mọi chủ).</summary>
    public bool HoldsOther(SqliteWriteGate gate, object? owner)
    {
        lock (held)
            return held.Exists(x => ReferenceEquals(x.Gate, gate) && (owner is null || !ReferenceEquals(x.Owner, owner)));
    }

    public void Add(WriteGateLease lease) { lock (held) held.Add(lease); }
    public void Remove(WriteGateLease lease) { lock (held) held.Remove(lease); }
}

/// <summary>Số liệu cổng ghi tại một thời điểm.</summary>
public sealed record SqliteWriteGateSnapshot(string Key, int Waiting, bool IsHeld, TimeSpan CurrentHold, string? CurrentOperation,
    long Acquired, long Timeouts, long Canceled, long NestedRejected, long OutsideLockWarnings, long GuardViolations, long HoldWarnings,
    int MaxQueue, TimeSpan MaxWait, TimeSpan TotalWait, TimeSpan MaxHold);
