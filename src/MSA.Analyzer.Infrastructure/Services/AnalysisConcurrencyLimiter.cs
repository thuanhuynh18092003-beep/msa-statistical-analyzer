using System.Globalization;
using Microsoft.Extensions.Configuration;
using MSA.Analyzer.Core.Studies;

namespace MSA.Analyzer.Infrastructure.Services;

/// <summary>
/// ADR-003 §4.1 bước 2 (TASK-031): giới hạn số phép tính phân tích (GR&amp;R, AR&amp;R) chạy đồng thời trong toàn tiến trình,
/// để vài phân tích AR&amp;R lớn không chiếm hết CPU. Pha tính chạy ngoài mọi giao dịch CSDL, nên việc chờ ở đây không giữ khóa ghi.
/// Đăng ký singleton. Cấu hình: <c>Analysis:MaxConcurrent</c> (mặc định <c>max(2, số nhân / 2)</c>),
/// <c>Analysis:QueueTimeoutSeconds</c> (mặc định 120 s; hết thời gian chờ thì báo bận, không tạo run).
/// </summary>
public sealed class AnalysisConcurrencyLimiter
{
    public const string BusyMessage = "Hệ thống đang bận xử lý các phân tích khác. Hãy thử lại sau ít phút.";
    public static readonly TimeSpan DefaultQueueTimeout = TimeSpan.FromSeconds(120);

    private readonly SemaphoreSlim gate;
    private int running;
    private int peak;

    public AnalysisConcurrencyLimiter(int maxConcurrent, TimeSpan queueTimeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrent, 1);
        if (queueTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(queueTimeout));
        MaxConcurrent = maxConcurrent;
        QueueTimeout = queueTimeout;
        gate = new SemaphoreSlim(maxConcurrent, maxConcurrent);
    }

    public int MaxConcurrent { get; }
    public TimeSpan QueueTimeout { get; }
    /// <summary>Số phép tính đang chạy (để kiểm thử và chẩn đoán).</summary>
    public int Running => Volatile.Read(ref running);
    /// <summary>Số phép tính chạy đồng thời lớn nhất đã quan sát.</summary>
    public int Peak => Volatile.Read(ref peak);

    public static int DefaultMaxConcurrent(int processorCount) => Math.Max(2, processorCount / 2);

    /// <summary>Đọc <c>Analysis:MaxConcurrent</c> và <c>Analysis:QueueTimeoutSeconds</c>; giá trị sai làm ứng dụng dừng khi khởi động.</summary>
    public static AnalysisConcurrencyLimiter FromConfiguration(IConfiguration configuration, int processorCount)
    {
        var max = ReadPositive(configuration, "Analysis:MaxConcurrent") ?? DefaultMaxConcurrent(processorCount);
        var timeout = ReadPositive(configuration, "Analysis:QueueTimeoutSeconds") is int seconds
            ? TimeSpan.FromSeconds(seconds) : DefaultQueueTimeout;
        return new(max, timeout);
    }

    private static int? ReadPositive(IConfiguration configuration, string key)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0) return number;
        throw new InvalidOperationException($"Cấu hình '{key}' = '{value}' không hợp lệ: phải là số nguyên dương.");
    }

    /// <summary>Chạy <paramref name="compute"/> khi có chỗ trống. Hết <see cref="QueueTimeout"/> thì ném <see cref="StudyOperationException"/>.</summary>
    public async Task<T> RunAsync<T>(Func<T> compute, CancellationToken ct)
    {
        if (!await gate.WaitAsync(QueueTimeout, ct)) throw new StudyOperationException(BusyMessage);
        try
        {
            var now = Interlocked.Increment(ref running);
            int seen;
            while (now > (seen = Volatile.Read(ref peak)) && Interlocked.CompareExchange(ref peak, now, seen) != seen) { }
            return compute();
        }
        finally
        {
            Interlocked.Decrement(ref running);
            gate.Release();
        }
    }
}
