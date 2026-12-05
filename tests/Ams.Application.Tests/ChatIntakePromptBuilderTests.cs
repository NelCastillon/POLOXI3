using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Ams.Application.Features.ChatIntake;
using Ams.Infrastructure.Configuration;
using Ams.Infrastructure.Persistence.ConnectionFactory;
using Ams.Infrastructure.Persistence.Repositories;
using Microsoft.Extensions.Options;
using Xunit;

namespace Ams.Application.Tests;

public sealed class ChatIntakePromptBuilderTests
{
    [Fact]
    public void Build_BoundsLargeSchemaAndHistoryWithoutTruncatingFacts()
    {
        var facts = new ChatIntakeFacts { BusinessName = "Insured & Partners", UnresolvedInstructions = ["Preserve the requested coverage"], RelationshipRequests = [new() { TableName = "Submissions.Submission", Action = "Update", Instruction = "Preserve description", SourceQuote = "Original instruction" }] };
        var schema = Enumerable.Range(0, 80).SelectMany(t => Enumerable.Range(0, 30).Select(c => new ChatIntakeSchemaField(t == 0 ? "Submissions.Submission" : $"Related.Table{t}", $"Column{c}", "nvarchar", 200, true))).ToArray();
        var message = "New instruction: keep café name and existing relationships.";
        var input = ChatIntakePromptBuilder.Build(facts, "DIRECT", message, schema, [], Enumerable.Repeat(new string('x', 5000), 30), 12000, 1000);
        Assert.True(input.Length + 1000 <= 12000);
        using var document = JsonDocument.Parse(input);
        var root = document.RootElement;
        Assert.Equal(message, root.GetProperty("newMessage").GetString());
        Assert.Equal(JsonSerializer.Serialize(facts, new JsonSerializerOptions(JsonSerializerDefaults.Web)), root.GetProperty("currentDraft").GetRawText());
        Assert.Equal(80, root.GetProperty("submissionRelationshipTables").GetArrayLength());
        Assert.Equal(30, root.GetProperty("submissionRelationshipSchema").GetProperty("Submissions.Submission").GetArrayLength());
        Assert.True(root.GetProperty("omittedSchemaTableCount").GetInt32() > 0);
        Assert.True(root.GetProperty("omittedHistoryMessageCount").GetInt32() > 0);
    }

    [Fact]
    public void Build_RejectsOversizedEssentialInputRatherThanTruncating()
    {
        var facts = new ChatIntakeFacts { Notes = new string('x', 8000) };
        var error = Assert.Throws<ValidationException>(() => ChatIntakePromptBuilder.Build(facts, "DIRECT", "Keep this", [], [], [], 4000, 1000));
        Assert.Contains("No facts were truncated", error.Message);
        Assert.Equal(8000, facts.Notes!.Length);
    }

    [Fact]
    public void Build_RejectsMissingBudgetAndOversizedRequiredSchema()
    {
        Assert.Throws<ValidationException>(() => ChatIntakePromptBuilder.Build(new(), "DIRECT", "Keep this", [], [], [], 0, 0));
        var facts = new ChatIntakeFacts { RelationshipRequests = [new() { TableName = "Submissions.Submission" }] };
        var schema = Enumerable.Range(0, 500).Select(c => new ChatIntakeSchemaField("Submissions.Submission", $"Column{c}", "nvarchar", 200, true)).ToArray();
        Assert.Throws<ValidationException>(() => ChatIntakePromptBuilder.Build(facts, "DIRECT", "Keep this", schema, [], [], 5000, 1000));
    }

    [SqlIntegrationFact]
    public async Task Build_LiveSchemaFitsActualConfiguredBudget()
    {
        var factory = new SqlConnectionFactory(Options.Create(new SqlOptions { ConnectionString = SqlIntegrationConnection.GetRequired() }));
        var chat = new ChatIntakeRepository(factory);
        var routes = new AiProviderRouteRepository(factory);
        var prompt = await chat.GetPromptAsync(Guid.Empty, CancellationToken.None);
        var safety = await routes.GetSafetyPolicyAsync(Guid.Empty);
        var schema = await chat.GetSubmissionSchemaAsync(CancellationToken.None);
        var options = await chat.GetOptionsAsync(Guid.Empty, CancellationToken.None);
        var facts = new ChatIntakeFacts { BusinessName = "Budget verification", UnresolvedInstructions = ["Review before creating anything."] };
        var input = ChatIntakePromptBuilder.Build(facts, "DIRECT", new string('x', 16000), schema, options, [], safety.MaximumInputCharacters, prompt.SystemPrompt.Length);
        Assert.True(input.Length + prompt.SystemPrompt.Length <= safety.MaximumInputCharacters);
        using var document = JsonDocument.Parse(input);
        Assert.Equal(schema.Select(f => f.TableName).Distinct().Count(), document.RootElement.GetProperty("submissionRelationshipTables").GetArrayLength());
    }
}
