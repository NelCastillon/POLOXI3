using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Ams.Api.Middlewares;
using Ams.Infrastructure.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Ams.Api.Tests;

public sealed class AiSafetyExceptionHandlingTests
{
    [Theory]
    [InlineData(true, 422)]
    [InlineData(false, 400)]
    public async Task ExpectedInputFailures_ReturnActionableProblemDetails(bool safety, int expectedStatus)
    {
        const string message = "The request exceeds the input budget. Your saved draft is unchanged.";
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var middleware = new ExceptionHandlingMiddleware(_ => throw (safety ? new AiSafetyViolationException(message) : new ValidationException(message)), NullLogger<ExceptionHandlingMiddleware>.Instance);
        await middleware.Invoke(context);
        Assert.Equal(expectedStatus, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var problem = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal(message, problem.RootElement.GetProperty("detail").GetString());
        Assert.Equal(expectedStatus, problem.RootElement.GetProperty("status").GetInt32());
    }
}
