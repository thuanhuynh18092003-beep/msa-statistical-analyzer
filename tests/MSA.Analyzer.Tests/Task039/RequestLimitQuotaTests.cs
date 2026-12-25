using Microsoft.AspNetCore.Http;
using MSA.Analyzer.Tests.Hosting;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Task039;

/// <summary>
/// TASK-039 mục 5 (R5-1, R5-2): hạn mức log của <see cref="RequestLimitLogger"/> tách theo nhóm: (a) kích thước/số trường/biểu mẫu (413/400),
/// (b) tần suất/đồng thời (429). Mỗi nhóm 30 dòng/60 giây, <c>SuppressedSinceLast</c> theo nhóm; định dạng dòng không đổi.
/// </summary>
public sealed class RequestLimitQuotaTests
{
    private static DefaultHttpContext Request(string path)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.Request.Path = path;
        return http;
    }

    private static long Suppressed(ListLogger<RequestLimitLogger>.Entry entry) => (long)entry.State.Single(s => s.Key == "Suppressed").Value!;
    private static RequestLimitKind Kind(ListLogger<RequestLimitLogger>.Entry entry) => (RequestLimitKind)entry.State.Single(s => s.Key == "LimitKind").Value!;

    [Fact]
    public void Forty429_ThenOne413_SameWindow_413IsStillLogged()
    {
        var log = new ListLogger<RequestLimitLogger>();
        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var sut = new RequestLimitLogger(log, clock);
        for (var i = 0; i < 40; i++) sut.Rejected(Request("/Account/Login"), RequestLimitKind.RateLimit, null, 429);
        clock.Advance(TimeSpan.FromSeconds(5));
        sut.Rejected(Request("/GRR/x/Worksheet"), RequestLimitKind.BodySize, 8_388_608, 413);

        Assert.Equal(31, log.Entries.Count);
        Assert.Equal(30, log.Entries.Count(x => Kind(x) == RequestLimitKind.RateLimit));
        var size = Assert.Single(log.Entries, x => Kind(x) == RequestLimitKind.BodySize);
        Assert.Equal(0L, Suppressed(size)); // 10 dòng 429 bị bỏ không tính vào nhóm kích thước
        // Định dạng dòng không đổi.
        Assert.Equal("Tu choi yeu cau vuot gioi han may chu: LimitKind=BodySize Limit=8388608 Method=POST Path=/GRR/x/Worksheet " +
                     "Handler=- ContentLength=- StudyId=- StatusCode=413 SuppressedSinceLast=0", size.Message);
    }

    [Fact]
    public void EachGroup_Max30PerWindow_SuppressedCountedPerGroup()
    {
        var log = new ListLogger<RequestLimitLogger>();
        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var sut = new RequestLimitLogger(log, clock);
        // Xen kẽ: 35 lần 413/400 (nhóm a) và 42 lần 429 (nhóm b) trong cùng cửa sổ.
        for (var i = 0; i < 42; i++)
        {
            if (i < 35)
                sut.Rejected(Request("/a"), (i % 3) switch
                {
                    0 => RequestLimitKind.BodySize, 1 => RequestLimitKind.FormValueCount, _ => RequestLimitKind.FormMalformed
                }, null, i % 3 == 0 ? 413 : 400);
            sut.Rejected(Request("/b"), RequestLimitKind.RateLimit, null, 429);
        }
        Assert.Equal(30, log.Entries.Count(x => Kind(x) != RequestLimitKind.RateLimit));
        Assert.Equal(30, log.Entries.Count(x => Kind(x) == RequestLimitKind.RateLimit));
        Assert.All(log.Entries, x => Assert.Equal(0L, Suppressed(x)));

        // Cửa sổ kế tiếp: dòng đầu của mỗi nhóm báo đúng số dòng bị bỏ của nhóm đó (5 và 12).
        clock.Advance(RequestLimitLogger.Window);
        sut.Rejected(Request("/b"), RequestLimitKind.RateLimit, null, 429);
        sut.Rejected(Request("/a"), RequestLimitKind.FormKeyLength, 2048, 400);
        sut.Rejected(Request("/a"), RequestLimitKind.FormValueLength, 4_194_304, 400);
        Assert.Equal(12L, Suppressed(log.Entries[^3]));
        Assert.Equal(5L, Suppressed(log.Entries[^2]));
        Assert.Equal(0L, Suppressed(log.Entries[^1]));
    }

    [Theory]
    [InlineData(RequestLimitKind.RateLimit, RequestLimitGroup.Rate)]
    [InlineData(RequestLimitKind.BodySize, RequestLimitGroup.Size)]
    [InlineData(RequestLimitKind.FormValueCount, RequestLimitGroup.Size)]
    [InlineData(RequestLimitKind.FormValueLength, RequestLimitGroup.Size)]
    [InlineData(RequestLimitKind.FormKeyLength, RequestLimitGroup.Size)]
    [InlineData(RequestLimitKind.FormMalformed, RequestLimitGroup.Size)]
    public void GroupOf_EveryKind(RequestLimitKind kind, RequestLimitGroup group)
    {
        Assert.Equal(group, RequestLimitLogger.GroupOf(kind));
        Assert.Equal(6, Enum.GetValues<RequestLimitKind>().Length); // thêm loại mới → phải xếp nhóm và cập nhật bảng này
    }
}
