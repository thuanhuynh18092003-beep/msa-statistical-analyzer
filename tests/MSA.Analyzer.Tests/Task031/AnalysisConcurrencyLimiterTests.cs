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

    [Fact]
    public async Task RunAsync_NeverExceedsMaxConcurrent()
    {
        var limiter = new AnalysisConcurrencyLimiter(2, TimeSpan.FromSeconds(30));
        var observed = 0;
        var tasks = Enumerable.Range(0, 8).Select(i => Task.Run(() => limiter.RunAsync(() =>
        {
            var now = limiter.Running;
            InterlockedMax(ref observed, now);
            Thread.Sleep(60);
            return i;
        }, default))).ToArray();
        Assert.Equal(Enumerable.Range(0, 8), (await Task.WhenAll(tasks)).Order());
        Assert.Equal(2, limiter.Peak);
        Assert.Equal(2, observed);
        Assert.Equal(0, limiter.Running);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while (value > (seen = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, seen) != seen) { }
    }

    /// <summary>Chờ có hạn (10 s) để test không treo khi bộ giới hạn hỏng (ví dụ không nhả chỗ).</summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Hết thời gian chờ điều kiện của bộ giới hạn.");
            await Task.Delay(5);
        }
    }

    [Fact]
    public async Task RunAsync_ReportsBusyAfterQueueTimeout_AndReleasesSlotsAfterExceptionsAndCancellation()
    {
        var limiter = new AnalysisConcurrencyLimiter(1, TimeSpan.FromMilliseconds(200));
        using var release = new ManualResetEventSlim();
        var holder = Task.Run(() => limiter.RunAsync(() => release.Wait(TimeSpan.FromSeconds(10)), default));
        await WaitUntilAsync(() => limiter.Running > 0);

        var busy = await Assert.ThrowsAsync<StudyOperationException>(() => limiter.RunAsync(() => 1, default));
        Assert.Equal(AnalysisConcurrencyLimiter.BusyMessage, busy.Message);
        // Hủy yêu cầu trong lúc đang xếp hàng (trước khi hết thời gian chờ): không chạy phép tính.
        var ran = false;
        using (var cts = new CancellationTokenSource(50))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => limiter.RunAsync(() => ran = true, cts.Token));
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
        var holder = Task.Run(() => shared.RunAsync(() => release.Wait(TimeSpan.FromSeconds(10)), default));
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
