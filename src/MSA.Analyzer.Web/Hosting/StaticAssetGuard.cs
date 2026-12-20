using System.Collections.Concurrent;
using Microsoft.AspNetCore.StaticAssets;
using Microsoft.Extensions.FileProviders;

namespace MSA.Analyzer.Web.Hosting;

/// <summary>
/// TASK-032 (quan sát BUG-034, "tệp tĩnh thiếu trả 200 rỗng"): <c>MapStaticAssets</c> dựng endpoint từ manifest lúc build, không từ tệp thật.
/// Bản triển khai thiếu tệp (chép sót, xóa nhầm, thiếu biến thể <c>.gz</c>/<c>.br</c>) vẫn khớp endpoint và trả <b>200 thân rỗng</b>,
/// nên lỗi triển khai không lộ ra. Lớp này bọc từng endpoint tệp tĩnh: tệp vật lý mà endpoint phục vụ (<see cref="StaticAssetDescriptor.AssetPath"/>,
/// kể cả biến thể nén) không có trong webroot → <b>404</b> (trang 404 tiếng Việt qua <c>UseStatusCodePagesWithReExecute</c>) và một dòng
/// Warning cho mỗi đường dẫn thiếu (một lần mỗi tiến trình, tránh làm ngập log). Tệp có thật thì phục vụ như cũ.
/// </summary>
public static class StaticAssetGuard
{
    public const string MissingFileMessage = "Thiếu tệp tĩnh trong webroot của bản triển khai";

    public static StaticAssetsEndpointConventionBuilder RequirePhysicalFiles(this StaticAssetsEndpointConventionBuilder builder,
        IFileProvider files, ILogger logger)
    {
        var reported = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        builder.Finally(endpoint =>
        {
            if (endpoint.Metadata.OfType<StaticAssetDescriptor>().FirstOrDefault() is not { } descriptor ||
                endpoint.RequestDelegate is not { } inner) return;
            var assetPath = descriptor.AssetPath;
            var route = descriptor.Route;
            endpoint.RequestDelegate = context =>
            {
                if (files.GetFileInfo(assetPath).Exists) return inner(context);
                if (reported.TryAdd(assetPath, true))
                    logger.LogWarning("{Message}: {AssetPath} (đường dẫn /{Route}). Trả 404; kiểm lại gói publish.", MissingFileMessage, assetPath, route);
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            };
        });
        return builder;
    }
}
