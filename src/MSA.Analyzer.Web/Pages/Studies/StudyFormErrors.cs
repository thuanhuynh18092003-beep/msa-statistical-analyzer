using Microsoft.AspNetCore.Mvc.ModelBinding;
using MSA.Analyzer.Core.Studies;

namespace MSA.Analyzer.Web.Pages.Studies;

/// <summary>
/// TASK-030: gắn lỗi giới hạn GR&amp;R (SPEC-GRR-LIMITS §3.1) vào biểu mẫu Tạo/Sửa Study. Quy tắc nằm ở
/// <see cref="GrrConfigurationLimits"/> (Core); lớp này chỉ ánh xạ lỗi sang <see cref="ModelStateDictionary"/>.
/// Máy chủ vẫn kiểm lại trong <c>StudyService</c> (LIM-010); lớp này để hiện đủ lỗi trong một lần gửi.
/// </summary>
internal static class StudyFormErrors
{
    /// <summary>Tiền tố biểu mẫu (<c>&lt;partial name="_StudyForm" for="Input" /&gt;</c>); lỗi chung dùng khóa này để hiện ở đầu form.</summary>
    public const string Prefix = "Input";

    private static readonly string[] DimensionFields =
        [nameof(StudySaveRequest.NumberOfParts), nameof(StudySaveRequest.NumberOfAppraisers), nameof(StudySaveRequest.NumberOfTrials)];

    /// <summary>
    /// Với Study GR&amp;R: thay lỗi <c>[Range]</c> chung (1–500/1–100/1–20) của trường kích thước bằng lỗi GR&amp;R tương ứng và
    /// thêm lỗi tích N. Trường có lỗi gán giá trị (chữ, số thập phân, rỗng) giữ nguyên lỗi đó; khi ấy không báo lỗi tích
    /// vì giá trị của trường không dùng được.
    /// </summary>
    public static void ApplyGrrLimits(ModelStateDictionary modelState, StudySaveRequest input, StoredStudyConfiguration? stored)
    {
        var errors = GrrConfigurationLimits.ValidateRequest(input, stored);
        if (errors.Count == 0) return;
        var bindingErrorFields = new HashSet<string>();
        foreach (var field in DimensionFields)
        {
            var key = $"{Prefix}.{field}";
            if (!modelState.TryGetValue(key, out var entry) || entry.Errors.Count == 0) continue;
            var range = StudySaveRequest.RangeMessageFor(field);
            var kept = entry.Errors.Where(error => error.ErrorMessage != range)
                .Select(error => string.IsNullOrEmpty(error.ErrorMessage) ? error.Exception?.Message ?? "" : error.ErrorMessage)
                .ToList();
            if (kept.Count > 0) bindingErrorFields.Add(field);
            if (kept.Count == entry.Errors.Count) continue;
            modelState.ClearValidationState(key);
            modelState.MarkFieldValid(key);
            foreach (var message in kept) modelState.AddModelError(key, message);
        }
        foreach (var error in errors)
        {
            if (error.Field is not null && bindingErrorFields.Contains(error.Field)) continue;
            if (error.Field is null && bindingErrorFields.Count > 0) continue;
            modelState.AddModelError(error.Field is null ? Prefix : $"{Prefix}.{error.Field}", error.Message);
        }
    }

    /// <summary>Lỗi từ <c>StudyService</c>: lỗi theo trường gắn vào ô tương ứng, lỗi chung hiện ở đầu form.</summary>
    public static void AddServiceErrors(ModelStateDictionary modelState, StudyOperationException exception)
    {
        if (exception.FieldErrors.Count == 0)
        {
            modelState.AddModelError(Prefix, exception.Message);
            return;
        }
        foreach (var error in exception.FieldErrors)
            modelState.AddModelError(error.Field is null ? Prefix : $"{Prefix}.{error.Field}", error.Message);
    }
}
