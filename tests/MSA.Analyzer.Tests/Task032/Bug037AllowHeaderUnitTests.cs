using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using MSA.Analyzer.Web.Hosting;

namespace MSA.Analyzer.Tests.Task032;

/// <summary>
/// BUG-037 (TASK-032): <see cref="SecurityHeaders.AllowHeaderForAsync"/> theo endpoint. Qua HTTP, endpoint sau <c>UseRouting</c> luôn đã là bản
/// biên dịch, nên nhánh phòng hờ "trang chưa nạp" (dùng <see cref="PageLoader"/>) chỉ kiểm được trực tiếp ở đây (mutation M03).
/// </summary>
public sealed class Bug037AllowHeaderUnitTests
{
    private static HandlerMethodDescriptor Handler(string method) => new() { HttpMethod = method };

    private sealed class StubPageLoader(params string[] methods) : PageLoader
    {
        public int Calls { get; private set; }

        [Obsolete("Overload cũ của framework; SecurityHeaders dùng overload có metadata.")]
        public override Task<CompiledPageActionDescriptor> LoadAsync(PageActionDescriptor actionDescriptor) =>
            throw new InvalidOperationException("Phải dùng overload có metadata của endpoint.");

        public override Task<CompiledPageActionDescriptor> LoadAsync(PageActionDescriptor actionDescriptor, EndpointMetadataCollection endpointMetadata)
        {
            Calls++;
            return Task.FromResult(new CompiledPageActionDescriptor { HandlerMethods = methods.Select(Handler).ToList() });
        }
    }

    private static (DefaultHttpContext Context, StubPageLoader Loader) Context(Endpoint? endpoint, params string[] loaderMethods)
    {
        var loader = new StubPageLoader(loaderMethods);
        var context = new DefaultHttpContext { RequestServices = new ServiceCollection().AddSingleton<PageLoader>(loader).BuildServiceProvider() };
        if (endpoint is not null) context.SetEndpoint(endpoint);
        return (context, loader);
    }

    private static Endpoint Endpoint(params object[] metadata) => new(_ => Task.CompletedTask, new EndpointMetadataCollection(metadata), "test");

    [Theory]
    [InlineData(new[] { "GET", "POST" }, "GET, HEAD, POST")]
    [InlineData(new[] { "GET" }, "GET, HEAD")]
    [InlineData(new string[0], "GET, HEAD")]
    public async Task PageNotYetLoaded_LoadsCompiledPage_ToFindHandlers(string[] methods, string expected)
    {
        var (context, loader) = Context(Endpoint(new PageActionDescriptor()), methods);
        Assert.Equal(expected, await SecurityHeaders.AllowHeaderForAsync(context));
        Assert.Equal(1, loader.Calls);
    }

    [Fact]
    public async Task CompiledPage_UsesItsHandlers_WithoutLoading()
    {
        var compiled = new CompiledPageActionDescriptor { HandlerMethods = [Handler("GET"), Handler("POST")] };
        var (context, loader) = Context(Endpoint(compiled), "GET");
        Assert.Equal("GET, HEAD, POST", await SecurityHeaders.AllowHeaderForAsync(context));
        Assert.Equal(0, loader.Calls);
    }

    [Fact]
    public async Task NoEndpoint_OrNonPageEndpoint_IsGetHead()
    {
        var (none, noneLoader) = Context(null, "POST");
        Assert.Equal("GET, HEAD", await SecurityHeaders.AllowHeaderForAsync(none));
        var (other, otherLoader) = Context(Endpoint(new object()), "POST");
        Assert.Equal("GET, HEAD", await SecurityHeaders.AllowHeaderForAsync(other));
        Assert.Equal(0, noneLoader.Calls + otherLoader.Calls);
    }
}
