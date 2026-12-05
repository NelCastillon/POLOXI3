using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ams.Application.Abstractions.Intelligence;
using Ams.Application.Features.ChatIntake;
using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Ams.Infrastructure.Persistence.Repositories;
using Ams.Infrastructure.Services;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Application.Tests;

public sealed class AzureOpenAiDictionarySchemaTests
{
    [Fact]
    public void Translation_RoundTripsFieldsNullsAndEmptyDictionary()
    {
        var schema=JsonNode.Parse("""{"type":"object","properties":{"values":{"type":"object","additionalProperties":{"type":["string","null"]}}}}""")!;
        var wire=schema.DeepClone();
        Assert.True(AzureOpenAiDictionarySchema.Translate(wire));
        Assert.Equal("array",wire["properties"]!["values"]!["type"]!.GetValue<string>());
        Assert.NotNull(schema["properties"]!["values"]!["additionalProperties"]);
        var content=JsonNode.Parse("""{"values":[{"key":"limit","value":"1000000"},{"key":"notes","value":null}]}""")!;
        var restored=AzureOpenAiDictionarySchema.Restore(content,schema)!;
        Assert.Equal("1000000",restored["values"]!["limit"]!.GetValue<string>());
        Assert.True(restored["values"]!.AsObject().ContainsKey("notes"));
        Assert.Null(restored["values"]!["notes"]);
        Assert.Empty(AzureOpenAiDictionarySchema.Restore(JsonNode.Parse("""{"values":[]}"""),schema)!["values"]!.AsObject());
        Assert.Throws<InvalidOperationException>(()=>AzureOpenAiDictionarySchema.Restore(JsonNode.Parse("""{"values":[{"key":"limit","value":"1"},{"key":"limit","value":"2"}]}"""),schema));
    }

    [SqlIntegrationFact]
    public async Task Provider_UsesStrictDictionaryWireSchemaAndRestoresActualChatContract()
    {
        var factory=new SqlConnectionFactory(Options.Create(new SqlOptions{ConnectionString=SqlIntegrationConnection.GetRequired()}));
        var prompt=await new ChatIntakeRepository(factory).GetPromptAsync(Guid.Empty,CancellationToken.None);
        var handler=new SchemaHandler();
        const string credential="AMS_TEST_DICTIONARY_SCHEMA_KEY";
        var previous=Environment.GetEnvironmentVariable(credential);
        Environment.SetEnvironmentVariable(credential,"test-only-not-a-real-key");
        try
        {
            var provider=new AzureOpenAiProvider(new HttpClient(handler));
            var context=new AiProviderContext(Guid.NewGuid(),"TEST","AZURE_OPENAI","TEST","TEST","https://example.invalid/",$"env://{credential}","2024-10-21",30);
            var result=await provider.GenerateAsync(new(context,"CHAT.SUBMISSION.INTAKE",prompt.SystemPrompt,"Test relationship",prompt.OutputSchemaJson,0,4000,"schema-test"));
            var facts=JsonSerializer.Deserialize<ChatIntakeFacts>(result.StructuredOutputJson!,new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            Assert.Equal("1000000",Assert.Single(facts.RelationshipRequests).Values["limit"]);
            Assert.True(handler.CheckedSchema);
        }
        finally { Environment.SetEnvironmentVariable(credential,previous); }
    }

    private sealed class SchemaHandler : HttpMessageHandler
    {
        public bool CheckedSchema { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            var body=JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            var schema=body["response_format"]!["json_schema"]!["schema"]!;
            var relationship=schema["properties"]!["relationshipRequests"]!["items"]!;
            Assert.Equal(relationship["properties"]!.AsObject().Select(p=>p.Key),relationship["required"]!.AsArray().Select(p=>p!.GetValue<string>()));
            Assert.Equal("array",relationship["properties"]!["values"]!["type"]!.GetValue<string>());
            AssertStrict(schema);
            CheckedSchema=true;
            var content="""{"relationshipRequests":[{"tableName":"Submissions.Submission","action":"Update","instruction":"Preserve limit","sourceQuote":"Limit 1000000","values":[{"key":"limit","value":"1000000"}]}]}""";
            var response=JsonSerializer.Serialize(new{choices=new[]{new{finish_reason="stop",message=new{content}}},usage=new{prompt_tokens=10,completion_tokens=10}});
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(response)};
        }
        private static void AssertStrict(JsonNode? node)
        {
            if(node is JsonArray array){foreach(var item in array)AssertStrict(item);return;}
            if(node is not JsonObject obj)return;
            if(obj["type"]?.ToJsonString()=="\"object\"" || obj["type"] is JsonArray types&&types.Any(t=>t?.ToJsonString()=="\"object\""))
            {
                Assert.False(obj["additionalProperties"]!.GetValue<bool>());
                Assert.NotNull(obj["properties"]);
                Assert.Equal(obj["properties"]!.AsObject().Select(p=>p.Key),obj["required"]!.AsArray().Select(p=>p!.GetValue<string>()));
            }
            foreach(var property in obj)AssertStrict(property.Value);
        }
    }
}
