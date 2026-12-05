using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Primitives;
using MSA.Analyzer.Web;

namespace MSA.Analyzer.Tests.Integration;

public sealed class SpecificationLimitBinderTests
{
    [Theory]
    [InlineData("0.32", "0.32")]
    [InlineData("0,42", "0.42")]
    [InlineData("-0,32", "-0.32")]
    [InlineData("1.000,42", null)]
    [InlineData("1,000.42", null)]
    [InlineData("1e-2", null)]
    public async Task BindsLimitsWithoutGroupingUnderVietnameseCulture(string raw, string? expected)
    {
        const string key = "Input.LowerSpecificationLimit";
        var state = new ModelStateDictionary();
        var action = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor(), state);
        var provider = new FormValueProvider(BindingSource.Form,
            new FormCollection(new Dictionary<string, StringValues> { [key] = raw }), CultureInfo.GetCultureInfo("vi-VN"));
        var metadata = new EmptyModelMetadataProvider().GetMetadataForType(typeof(decimal?));
        var context = DefaultModelBindingContext.CreateBindingContext(action, provider, metadata, null, key);
        await new SpecificationLimitBinder().BindModelAsync(context);
        if (expected is null) Assert.False(state.IsValid);
        else Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), context.Result.Model);
    }
}
