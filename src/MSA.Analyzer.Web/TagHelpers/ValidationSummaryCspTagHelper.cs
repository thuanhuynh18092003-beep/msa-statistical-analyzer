using Microsoft.AspNetCore.Razor.TagHelpers;

namespace MSA.Analyzer.Web.TagHelpers;

/// <summary>
/// TASK-036 (ADR-005 §4.1 quy tắc 3): <c>asp-validation-summary="All"</c> khi chưa có lỗi được ASP.NET Core render kèm phần tử giữ chỗ
/// <c>&lt;li style="display:none"&gt;&lt;/li&gt;</c> (DefaultHtmlGenerator). CSP <c>style-src 'self'</c> chặn thuộc tính <c>style</c> đó
/// (vi phạm CSP trong console và dấu chấm đầu dòng rỗng hiện ra). Tag helper này chạy sau <c>ValidationSummaryTagHelper</c> và thay đúng
/// phần tử giữ chỗ bằng <c>&lt;li hidden&gt;&lt;/li&gt;</c>: vẫn ẩn, jQuery Validation Unobtrusive vẫn dùng <c>ul</c> như trước
/// (xóa danh sách rồi thêm lỗi). Không đổi nội dung thông báo lỗi.
/// </summary>
[HtmlTargetElement("div", Attributes = "asp-validation-summary")]
public sealed class ValidationSummaryCspTagHelper : TagHelper
{
    public const string Placeholder = "<li style=\"display:none\"></li>";
    public const string Replacement = "<li hidden></li>";

    /// <summary>Sau <c>ValidationSummaryTagHelper</c> (Order = -1000).</summary>
    public override int Order => 1000;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (output.PostContent.IsEmptyOrWhiteSpace) return;
        var html = output.PostContent.GetContent();
        if (html.Contains(Placeholder, StringComparison.Ordinal))
            output.PostContent.SetHtmlContent(html.Replace(Placeholder, Replacement, StringComparison.Ordinal));
    }
}
