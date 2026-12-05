using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Ams.Application.Features.ChatIntake;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Ams.Api.Tests;

public sealed class ChatIntakeRequestValidationTests
{
    public static IEnumerable<object[]> Requests()
    {
        yield return [new ChatIntakeStartRequest("PROMPT"), true];
        yield return [new ChatIntakeStartRequest(""), false];
        yield return [new ChatIntakeStartRequest(new string('x', 51)), false];
        yield return [new ChatIntakeAnalyzeRequest("Prepare a draft", 0), true];
        yield return [new ChatIntakeAnalyzeRequest("x", 0), false];
        yield return [new ChatIntakeAnalyzeRequest(new string('x', 16001), 0), false];
        yield return [new ChatIntakeAnalyzeRequest("Prepare a draft", -1), false];
        yield return [new ChatIntakeDecisions(null, null, null, true, true, false, 0), true];
        yield return [new ChatIntakeDecisions(null, null, null, true, true, false, -1), false];
        yield return [new ChatIntakeCreateRequest(1, Guid.NewGuid()), true];
        yield return [new ChatIntakeCreateRequest(0, Guid.NewGuid()), false];
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public void MvcAndApplicationValidation_AgreeAfterJsonRoundTrip(object request, bool valid)
    {
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var payload = JsonSerializer.Serialize(request, request.GetType(), json);
        var restored = JsonSerializer.Deserialize(payload, request.GetType(), json)!;
        Assert.Equal(payload, JsonSerializer.Serialize(restored, request.GetType(), json));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddControllers();
        using var provider = services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = provider };
        var context = new ActionContext(http, new RouteData(), new ActionDescriptor(), new ModelStateDictionary());
        var validator = provider.GetRequiredService<IObjectModelValidator>();
        validator.Validate(context, null, string.Empty, restored);
        Assert.Equal(valid, context.ModelState.IsValid);
        Assert.Equal(valid, Validator.TryValidateObject(restored, new ValidationContext(restored), [], true));
    }
}
