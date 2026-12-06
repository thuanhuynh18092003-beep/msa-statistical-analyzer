using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Hosting;

/// <summary>Đồng hồ giả cho test (không cần gói Microsoft.Extensions.TimeProvider.Testing).</summary>
public sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; private set; } = start;
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>Logger ghi lại các bản ghi để kiểm nội dung.</summary>
public sealed class ListLogger<T> : ILogger<T>
{
    public sealed record Entry(LogLevel Level, EventId EventId, string Message, IReadOnlyList<KeyValuePair<string, object?>> State);
    public List<Entry> Entries { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Add(new(logLevel, eventId, formatter(state, exception),
            state as IReadOnlyList<KeyValuePair<string, object?>> ?? []));
}

/// <summary>BUG-014 (DEV-FIX-027B): log cảnh báo khi từ chối yêu cầu vượt giới hạn.</summary>
public sealed class RequestLimitLoggerTests
{
    private static DefaultHttpContext Request(string path = "/GRR/6b12132d-615b-4673-b51e-b072a2d0be29/Worksheet", string query = "?handler=Save",
        long? contentLength = 123_456)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.Request.Path = path;
        http.Request.QueryString = new QueryString(query);
        http.Request.ContentLength = contentLength;
        http.Request.ContentType = "application/x-www-form-urlencoded";
        http.Request.RouteValues["studyId"] = "6b12132d-615b-4673-b51e-b072a2d0be29";
        return http;
    }

    [Fact]
    public void Rejected_LogsWarningWithPathMethodLimitAndStudy_ButNoFormContent()
    {
        var log = new ListLogger<RequestLimitLogger>();
        var sut = new RequestLimitLogger(log, new ManualTimeProvider(DateTimeOffset.UnixEpoch));
        var http = Request();
        http.Request.Form = new FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
        {
            ["Measurements[0]"] = "12.345", ["Token"] = "bi-mat"
        });
        sut.Rejected(http, RequestLimitKind.FormValueCount, 10_032, 400);

        var entry = Assert.Single(log.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal(2701, entry.EventId.Id);
        Assert.Contains("FormValueCount", entry.Message);
        Assert.Contains("LimitKind=FormValueCount Limit=10032", entry.Message);
        Assert.Contains("Method=POST Path=/GRR/6b12132d-615b-4673-b51e-b072a2d0be29/Worksheet", entry.Message);
        Assert.Contains("Handler=Save", entry.Message);
        Assert.Contains("ContentLength=123456", entry.Message);
        Assert.Contains("StudyId=6b12132d-615b-4673-b51e-b072a2d0be29", entry.Message);
        Assert.Contains("StatusCode=400 SuppressedSinceLast=0", entry.Message);
        Assert.DoesNotContain("12.345", entry.Message);
        Assert.DoesNotContain("bi-mat", entry.Message);
        Assert.DoesNotContain("Measurements", entry.Message);
        Assert.Equal(RequestLimitKind.FormValueCount, entry.State.Single(x => x.Key == "LimitKind").Value);
    }

    [Fact]
    public void Rejected_IsRateLimited_AndReportsSuppressedCountInNextWindow()
    {
        var log = new ListLogger<RequestLimitLogger>();
        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var sut = new RequestLimitLogger(log, clock);
        for (var i = 0; i < RequestLimitLogger.MaxEntriesPerWindow + 7; i++)
            sut.Rejected(Request(), RequestLimitKind.BodySize, 8_388_608, 413);
        Assert.Equal(RequestLimitLogger.MaxEntriesPerWindow, log.Entries.Count);
        Assert.All(log.Entries, x => Assert.Equal(0L, x.State.Single(s => s.Key == "Suppressed").Value));

        clock.Advance(RequestLimitLogger.Window - TimeSpan.FromSeconds(1));
        sut.Rejected(Request(), RequestLimitKind.BodySize, 8_388_608, 413);
        Assert.Equal(RequestLimitLogger.MaxEntriesPerWindow, log.Entries.Count); // vẫn trong cửa sổ cũ

        clock.Advance(TimeSpan.FromSeconds(1));
        sut.Rejected(Request(), RequestLimitKind.BodySize, 8_388_608, 413);
        var last = log.Entries[^1];
        Assert.Equal(RequestLimitLogger.MaxEntriesPerWindow + 1, log.Entries.Count);
        Assert.Equal(8L, last.State.Single(s => s.Key == "Suppressed").Value);
        Assert.Contains("BodySize", last.Message);
        Assert.Contains("Limit=8388608", last.Message);
        Assert.Contains("SuppressedSinceLast=8", last.Message);
    }

    [Fact]
    public void Rejected_SanitizesValuesTakenFromTheRequest()
    {
        var log = new ListLogger<RequestLimitLogger>();
        var sut = new RequestLimitLogger(log, TimeProvider.System);
        var http = Request(query: "?handler=Save%0d%0awarn:%20gia-mao", contentLength: null);
        sut.Rejected(http, RequestLimitKind.BodySize, null, 413);
        var message = Assert.Single(log.Entries).Message;
        Assert.DoesNotContain("\n", message);
        Assert.DoesNotContain("\r", message);
        Assert.Contains("ContentLength=- ", message);
        Assert.Contains("Handler=Save??warn??gia-mao", message);
        Assert.Contains("Limit=- ", message);
        Assert.True(message.All(char.IsAscii), message);
        Assert.Equal("-", RequestLimitLogger.Safe(null, 10));
        Assert.Equal("abc", RequestLimitLogger.Safe("abcdef", 3));
        Assert.Equal("a?b", RequestLimitLogger.Safe("a\nb", 10));
    }
}
