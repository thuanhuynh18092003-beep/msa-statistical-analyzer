namespace MSA.Analyzer.Web.ViewModels;

/// <summary>TASK-045: khung lỗi của thao tác tem QR (câu tiếng Việt, mã quy tắc và lý do) — khối "Tem QR", trang Kết quả, trang tem.</summary>
public sealed record QrFailureBlock(string Message, IReadOnlyList<string> RuleCodes, IReadOnlyList<string> Reasons);
