using Ams.Application.Abstractions.Intelligence;
using Ams.Infrastructure.Services;
using System.Reflection;
using System.Text.Json.Nodes;
using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Ams.Infrastructure.Persistence.Repositories;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Application.Tests;

public sealed class AzureOpenAiProviderHealthTests
{
    [Fact]
    public void StrictSchema_NormalizesNullableObjectsArraysAndDefinitions()
    {
        var schema=JsonNode.Parse("""
        {"type":"object","properties":{"newContact":{"type":["object","null"],"properties":{"firstName":{"type":["string","null"]}}},"tasks":{"type":"array","items":{"type":"object","properties":{"title":{"type":"string"}}}},"choice":{"anyOf":[{"type":"object","properties":{"value":{"type":"string"}}},{"type":"null"}]}},"$defs":{"Contact":{"type":["null","object"],"properties":{"name":{"type":"string"}}}},"definitions":{"Legacy":{"type":"object","properties":{"id":{"type":"string"}}}}}
        """)!;
        Normalize(schema);
        AssertClosed(schema);
        AssertClosed(schema["properties"]!["newContact"]!);
        AssertClosed(schema["properties"]!["tasks"]!["items"]!);
        AssertClosed(schema["properties"]!["choice"]!["anyOf"]![0]!);
        AssertClosed(schema["$defs"]!["Contact"]!);
        AssertClosed(schema["definitions"]!["Legacy"]!);
        Assert.Equal("null",schema["properties"]!["newContact"]!["type"]![1]!.GetValue<string>());
    }

    [SqlIntegrationFact]
    public async Task StrictSchema_ClosesApprovedChatContactWithoutChangingDatabaseSchema()
    {
        var factory=new SqlConnectionFactory(Options.Create(new SqlOptions{ConnectionString=SqlIntegrationConnection.GetRequired()}));
        var prompt=await new ChatIntakeRepository(factory).GetPromptAsync(Guid.Empty,CancellationToken.None);
        var schema=JsonNode.Parse(prompt.OutputSchemaJson)!;
        Normalize(schema);
        AssertClosed(schema["properties"]!["newContact"]!);
        AssertClosed(schema["properties"]!["relationshipRequests"]!["items"]!);
        AssertClosed(schema["properties"]!["followUpTasks"]!["items"]!);
        Assert.Equal("null",schema["properties"]!["newContact"]!["type"]![1]!.GetValue<string>());
    }

    private static void Normalize(JsonNode schema)
        => typeof(AzureOpenAiProvider).GetMethod("NormalizeStrictSchema",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[schema]);

    private static void AssertClosed(JsonNode schema)
    {
        Assert.False(schema["additionalProperties"]!.GetValue<bool>());
        Assert.Equal(schema["properties"]!.AsObject().Select(p=>p.Key),schema["required"]!.AsArray().Select(p=>p!.GetValue<string>()));
    }

    [Fact]
    public async Task CheckHealth_ValidatesRouteWithoutCallingUnsupportedModelListEndpoint()
    {
        var handler=new RejectingHandler();
        var provider=new AzureOpenAiProvider(new HttpClient(handler));
        var context=new AiProviderContext(Guid.NewGuid(),"AZURE_OPENAI","AZURE_OPENAI","gpt-4.1-mini","gpt-4.1-mini","https://agencybinder-1226-resource.cognitiveservices.azure.com/",null,"2024-10-21",30);

        var health=await provider.CheckHealthAsync(context);

        Assert.Equal("HEALTHY",health.StatusCode);
        Assert.Equal(0,handler.RequestCount);
    }

    [Fact]
    public async Task CheckHealth_RejectsAnUnresolvedEndpointReference()
    {
        const string variable="AMS_TEST_MISSING_AZURE_OPENAI_ENDPOINT";
        Environment.SetEnvironmentVariable(variable,null);
        var provider=new AzureOpenAiProvider(new HttpClient(new RejectingHandler()));
        var context=new AiProviderContext(Guid.NewGuid(),"AZURE_OPENAI","AZURE_OPENAI","gpt-4.1-mini","gpt-4.1-mini",$"env://{variable}",null,"2024-10-21",30);

        var health=await provider.CheckHealthAsync(context);

        Assert.Equal("UNHEALTHY",health.StatusCode);
        Assert.Contains(variable,health.Message,StringComparison.Ordinal);
    }

    private sealed class RejectingHandler:HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            RequestCount++;
            throw new InvalidOperationException("Health validation must not make a network request.");
        }
    }
}
