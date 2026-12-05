using System.Globalization;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using MSA.Analyzer.Core.Studies;

namespace MSA.Analyzer.Web;

public sealed class SpecificationLimitBinder : IModelBinder, IModelBinderProvider
{
    public IModelBinder? GetBinder(ModelBinderProviderContext context) =>
        context.Metadata.ContainerType == typeof(StudySaveRequest) &&
        context.Metadata.PropertyName is nameof(StudySaveRequest.LowerSpecificationLimit) or nameof(StudySaveRequest.UpperSpecificationLimit)
            ? this : null;

    public Task BindModelAsync(ModelBindingContext context)
    {
        var value = context.ValueProvider.GetValue(context.ModelName);
        if (value == ValueProviderResult.None) return Task.CompletedTask;
        context.ModelState.SetModelValue(context.ModelName, value);
        var raw = value.FirstValue?.Trim();
        if (value.Length == 1 && string.IsNullOrEmpty(raw))
            context.Result = ModelBindingResult.Success(null);
        else if (value.Length == 1 && decimal.TryParse(raw?.Replace(',', '.'),
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var limit))
            context.Result = ModelBindingResult.Success(limit);
        else
            context.ModelState.TryAddModelError(context.ModelName,
                "Nhập số với dấu chấm hoặc dấu phẩy thập phân, không dùng dấu phân nhóm.");
        return Task.CompletedTask;
    }
}
