using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MSA.Analyzer.Core.Interfaces;
using MSA.Analyzer.Core.Studies;
using MSA.Analyzer.Infrastructure.DependencyInjection;
using MSA.Analyzer.Infrastructure.Services;

namespace MSA.Analyzer.Tests.Task031;

/// <summary>TASK-031 (ADR-003 §4.1 bước 2, ADR-002 §4.7): giới hạn số phân tích chạy đồng thời.</summary>
public sealed class AnalysisConcurrencyLimiterTests
{
    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    [InlineData(4, 2)]
    [InlineData(5, 2)]
    [InlineData(6, 3)]
    [InlineData(12, 6)]
    [InlineData(64, 32)]
    public void DefaultMaxConcurrent_IsMaxOfTwoAndHalfTheCores(int cores, int expected) =>
        Assert.Equal(expected, AnalysisConcurrencyLimiter.DefaultMaxConcurrent(cores));

    private static IConfiguration Config(params (string Key, string Value)[] values) => new ConfigurationBuilder()
        .AddInMemoryCollection(values.Select(x => new KeyValuePair<string, string?>(x.Key, x.Value))).Build();

    [Fact]
    public void FromConfiguration_UsesDefaults_OrConfiguredPositiveIntegers()
    {
        var defaults = AnalysisConcurrencyLimiter.FromConfiguration(Config(), 12);
        Assert.Equal(6, defaults.MaxConcurrent);
        Assert.Equal(TimeSpan.FromSeconds(120), defaults.QueueTimeout);
        var configured = AnalysisConcurrencyLimiter.FromConfiguration(
            Config(("Analysis:MaxConcurrent", "3"), ("Analysis:QueueTimeoutSeconds", "15")), 12);
        Assert.Equal(3, configured.MaxConcurrent);
        Assert.Equal(TimeSpan.FromSeconds(15), configured.QueueTimeout);
        Assert.Equal(2, AnalysisConcurrencyLimiter.FromConfiguration(Config(("Analysis:MaxConcurrent", " ")), 1).MaxConcurrent);
    }

    [Theory]
    [InlineData("Analysis:MaxConcurrent", "0")]
    [InlineData("Analysis:MaxConcurrent", "-1")]
    [InlineData("Analysis:MaxConcurrent", "abc")]
    [InlineData("Analysis:MaxConcurrent", "1.5")]
    [InlineData("Analysis:MaxConcurrent", "99999999999")]
    [InlineData("Analysis:QueueTimeoutSeconds", "0")]
    [InlineData("Analysis:QueueTimeoutSeconds", "+5")]
    public void FromConfiguration_RejectsInvalidValues(string key, string value)
    {
        var error = Assert.Throws<InvalidOperationException>(() => AnalysisConcurrencyLimiter.FromConfiguration(Config((key, value)), 4));
        Assert.Contains(key, error.Message);
        Assert.Contains("số nguyên dương", error.Message);
    }

    [Fact]
    public void Constructor_RejectsNonPositiveArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new AnalysisConcurrencyLimiter(0, TimeSpan.FromSeconds(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AnalysisConcurrencyLimiter(1, TimeSpan.Zero));
    }

    /// <summary>
    /// Không bao giờ vượt <c>max</c>, và đạt đủ <c>max</c> khi có đủ người gọi đồng thời.
    /// DEV-FIX-062 (BUG-062): người gọi chạy trên luồng riêng (<see cref="TaskCreationOptions.LongRunning"/>) và xuất phát cùng lúc
    /// qua <see cref="Barrier"/>, nên không dựa vào thread pool còn luồng rảnh. Phép tính đầu tiên thấy <c>Running == max</c> giữ chỗ
    /// tới khi mọi người gọi đã gọi <c>RunAsync</c> và thêm một khoảng ngắn, để bộ giới hạn cho vượt (nếu hỏng) kịp lộ ra;
    /// các phép tính khác giữ chỗ tới lúc đó (có hạn giờ). Hết hạn giờ mà chưa đạt <c>max</c> thì test đỏ.
    /// DEV-FIX-063 (QS-062-1): "đạt <c>max</c>" đo bằng bộ đếm riêng của test (số phép tính đang ở trong <c>Compute</c>), không chỉ đọc
    /// <c>limiter.Running</c>. Bộ giới hạn tăng bộ đếm nhưng tuần tự hóa phép tính (đột biến L3B) không bao giờ có đủ <c>max</c> phép tính
    /// chồng nhau nên luôn đỏ khi <c>max</c> ≥ 2; bộ giới hạn cho vượt <c>max</c> làm <c>computePeak</c> &gt; <c>max</c>.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task RunAsync_NeverExceedsMaxConcurrent(int max)
    {
        const int callers = 8;
        var hold = TimeSpan.FromSeconds(10);
        var limiter = new AnalysisConcurrencyLimiter(max, TimeSpan.FromSeconds(30));
        var observed = 0;
        var inCompute = 0;
        var computePeak = 0;
        var arrived = 0;
        var holdTimedOut = false;
        using var start = new Barrier(callers);
        using var reachedMax = new ManualResetEventSlim();

        int Compute(int i)
        {
            // Bộ đếm riêng của test: số phép tính thật sự đang chạy chồng nhau (không dựa vào bộ đếm của limiter).
            var now = Interlocked.Increment(ref inCompute);
            InterlockedMax(ref computePeak, now);
            InterlockedMax(ref observed, limiter.Running);
            try
            {
                return Hold(i, now);
            }
            finally
            {
                Interlocked.Decrement(ref inCompute);
            }
        }

        int Hold(int i, int now)
        {
            if (now >= max && !reachedMax.IsSet)
            {
                // Chờ mọi người gọi đã vào RunAsync (họ chạy trên luồng riêng nên tới được), rồi giữ thêm 100 ms.
                var deadline = Environment.TickCount64 + (long)hold.TotalMilliseconds;
                while (Volatile.Read(ref arrived) < callers && Environment.TickCount64 < deadline) Thread.Sleep(1);
                Thread.Sleep(100);
                InterlockedMax(ref computePeak, Volatile.Read(ref inCompute));
                InterlockedMax(ref observed, limiter.Running);
                reachedMax.Set();
            }
            else if (!reachedMax.Wait(hold))
            {
                // Bộ giới hạn không cho đủ max phép tính chạy cùng lúc: ghi lỗi, nhả các phép tính còn lại để test kết thúc nhanh.
                Volatile.Write(ref holdTimedOut, true);
                reachedMax.Set();
            }
            InterlockedMax(ref observed, limiter.Running);
            return i;
        }

        var tasks = Enumerable.Range(0, callers).Select(i => Task.Factory.StartNew(() =>
        {
            Assert.True(start.SignalAndWait(hold), "Người gọi không xuất phát cùng lúc.");
            Interlocked.Increment(ref arrived);
            // Phần đồng bộ của RunAsync (chiếm chỗ ngay nếu còn, rồi chạy phép tính) chạy trên chính luồng riêng này.
            return limiter.RunAsync(() => Compute(i), default);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap()).ToArray();

        Assert.Equal(Enumerable.Range(0, callers), (await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(60))).Order());
        Assert.False(Volatile.Read(ref holdTimedOut), $"Không đạt đủ {max} phép tính chạy đồng thời dù có {callers} người gọi cùng lúc.");
        Assert.Equal(max, limiter.Peak);
        Assert.Equal(max, observed);
        Assert.Equal(max, computePeak);
        Assert.Equal(0, Volatile.Read(ref inCompute));
        Assert.Equal(0, limiter.Running);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while (value > (seen = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, seen) != seen) { }
    }

    /// <summary>
    /// Chờ có hạn (60 s; DEV-FIX-062: trước là 10 s) để test không treo khi bộ giới hạn hỏng (ví dụ không nhả chỗ).
    /// Hạn rộng vì khi thread pool đang bị các test khác chiếm, phần tiếp theo của test có thể chạy chậm.
    /// </summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.Add(TestRendezvous.Timeout);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Hết thời gian chờ điều kiện của bộ giới hạn.");
            await Task.Delay(5);
        }
    }

    /// <summary>
    /// Giữ một chỗ của bộ giới hạn trên luồng riêng (DEV-FIX-062: không chặn luồng thread pool) tới khi <paramref name="release"/>
    /// được đặt; hạn <see cref="TestRendezvous.Timeout"/>. Kết quả false nghĩa là hết hạn mà chưa được nhả.
    /// </summary>
    private static Task<bool> HoldSlotOnOwnThread(AnalysisConcurrencyLimiter limiter, ManualResetEventSlim release) =>
        Task.Factory.StartNew(() => limiter.RunAsync(() => release.Wait(TestRendezvous.Timeout), default),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

    [Fact]
    public async Task RunAsync_ReportsBusyAfterQueueTimeout_AndReleasesSlotsAfterExceptionsAndCancellation()
    {
        var limiter = new AnalysisConcurrencyLimiter(1, TimeSpan.FromMilliseconds(200));
        using var release = new ManualResetEventSlim();
        var holder = HoldSlotOnOwnThread(limiter, release);
        await WaitUntilAsync(() => limiter.Running > 0);

        var busy = await Assert.ThrowsAsync<StudyOperationException>(() => limiter.RunAsync(() => 1, default));
        Assert.Equal(AnalysisConcurrencyLimiter.BusyMessage, busy.Message);
        // Hủy yêu cầu trong lúc đang xếp hàng (trước khi hết thời gian chờ): không chạy phép tính.
        // DEV-FIX-062: hủy chủ động khi yêu cầu chắc chắn đang xếp hàng, thay vì hẹn giờ 50 ms (callback hẹn giờ cần thread pool;
        // khi pool bị chiếm nó có thể chạy sau hạn xếp hàng 200 ms).
        var ran = false;
        using (var cts = new CancellationTokenSource())
        {
            var queued = limiter.RunAsync(() => ran = true, cts.Token);
            Assert.False(queued.IsCompleted, "Yêu cầu thứ hai phải đang xếp hàng.");
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        }
        Assert.False(ran);
        Assert.Equal(1, limiter.Running);
        release.Set();
        Assert.True(await holder);

        await Assert.ThrowsAsync<InvalidOperationException>(() => limiter.RunAsync<int>(() => throw new InvalidOperationException(), default));
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => limiter.RunAsync(() => 1, cancelled.Token));
        }
        Assert.Equal(0, limiter.Running);
        Assert.Equal(7, await limiter.RunAsync(() => 7, default));
    }

    [Fact]
    public async Task Arr_AnalysesOfDifferentStudies_RunOneAtATime_WhenLimitIsOne()
    {
        await using var database = await Task031Db.CreateAsync(timeoutSeconds: 10);
        var studies = new List<(Guid Id, Guid Token, int Version)>();
        for (var i = 0; i < 3; i++) studies.Add(await database.SeedArrAsync($"T031-LIM-{i}"));
        var limiter = new AnalysisConcurrencyLimiter(1, TimeSpan.FromSeconds(30));
        var observed = 0;
        var calculator = new HookedArrCalculator(() => { InterlockedMax(ref observed, limiter.Running); Thread.Sleep(100); });
        var results = await Task.WhenAll(studies.Select(s => Task.Run(async () =>
        {
            await using var db = database.Context();
            return await new ArrAnalysisService(db, new ArrWorksheetService(db), calculator, limiter).AnalyzeAsync(s.Id, s.Token, s.Version, default);
        })));
        Assert.Equal(3, results.Distinct().Count());
        Assert.Equal(1, limiter.Peak);
        Assert.Equal(1, observed);
        foreach (var s in studies) Assert.Equal((0, 1), await database.RunCountsAsync(s.Id));
    }

    [Fact]
    public async Task DependencyInjection_SharesOneLimiter_ForGrrAndArrAnalyses()
    {
        await using var database = await Task031Db.CreateAsync();
        var grr = await database.SeedGrrAsync("T031-DI-GRR");
        var arr = await database.SeedArrAsync("T031-DI-ARR");
        var services = new ServiceCollection();
        services.AddAnalyzerInfrastructure(Config(("ConnectionStrings:AnalyzerDatabase", database.ConnectionString),
            ("Analysis:MaxConcurrent", "1"), ("Analysis:QueueTimeoutSeconds", "1")));
        var runningInside = -1;
        AnalysisConcurrencyLimiter? shared = null;
        services.AddScoped<IAttributeAgreementCalculator>(_ => new HookedArrCalculator(() => runningInside = shared!.Running));
        await using var provider = services.BuildServiceProvider();
        shared = provider.GetRequiredService<AnalysisConcurrencyLimiter>();
        Assert.Same(shared, provider.GetRequiredService<AnalysisConcurrencyLimiter>());
        Assert.Equal(1, shared.MaxConcurrent);

        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ArrAnalysisService>().AnalyzeAsync(arr.Id, arr.Token, arr.Version, default);
        Assert.Equal(1, runningInside);

        // Giữ chỗ duy nhất: phân tích GR&R qua DI phải chờ rồi báo bận, không tạo run.
        using var release = new ManualResetEventSlim();
        var holder = HoldSlotOnOwnThread(shared, release);
        await WaitUntilAsync(() => shared.Running > 0);
        await using (var scope = provider.CreateAsyncScope())
        {
            var error = await Assert.ThrowsAsync<StudyOperationException>(() =>
                scope.ServiceProvider.GetRequiredService<GrrWorksheetService>().AnalyzeAsync(grr.Id, grr.Token, grr.Version, default));
            Assert.Equal(AnalysisConcurrencyLimiter.BusyMessage, error.Message);
        }
        release.Set();
        await holder;
        Assert.Equal((0, 0), await database.RunCountsAsync(grr.Id));
        await using (var scope = provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<GrrWorksheetService>().AnalyzeAsync(grr.Id, grr.Token, grr.Version, default);
        Assert.Equal((1, 0), await database.RunCountsAsync(grr.Id));
    }
}
