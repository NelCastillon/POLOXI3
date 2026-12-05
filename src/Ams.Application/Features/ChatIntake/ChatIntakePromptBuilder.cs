using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace Ams.Application.Features.ChatIntake;

public static class ChatIntakePromptBuilder
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Build(ChatIntakeFacts facts, string inputKind, string newMessage,
        IReadOnlyList<ChatIntakeSchemaField> schema, IReadOnlyList<ChatIntakeOption> options,
        IEnumerable<string> previousMessages, int maximumInputCharacters, int systemPromptCharacters,
        IReadOnlyList<Ams.Application.Features.SubmissionIntake.IntakeCoverageDefinition>? coverageCatalog = null)
    {
        var budget = (long)maximumInputCharacters - systemPromptCharacters;
        if (maximumInputCharacters <= 0 || budget <= 0)
            throw new ValidationException("The approved chat prompt exceeds the configured AI input budget. Contact your administrator. Your saved draft is unchanged.");

        var tables = schema.GroupBy(f => f.TableName, StringComparer.OrdinalIgnoreCase).ToArray();
        var requiredTables = facts.RelationshipRequests.Select(r => r.TableName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var includedSchema = new Dictionary<string, object[][]>(StringComparer.OrdinalIgnoreCase);
        var messages = new List<string>();
        var history = previousMessages.ToArray();
        string Serialize() => JsonSerializer.Serialize(new
        {
            currentDraft = facts, inputKind, newMessage,
            configuredCoverageTypes = coverageCatalog,
            configuredOptions = options.GroupBy(o => o.OptionGroup).ToDictionary(g => g.Key, g => g.Select(o => new[] { o.OptionCode, o.DisplayName }).ToArray()),
            submissionRelationshipTables = tables.Select(t => t.Key).ToArray(),
            submissionRelationshipSchema = includedSchema,
            schemaColumnFormat = new[] { "ColumnName", "DataType", "MaxLengthBytes", "IsNullable" },
            omittedSchemaTableCount = tables.Length - includedSchema.Count,
            messages, omittedHistoryMessageCount = history.Length - messages.Count,
            contextInstructions = "Current draft and newMessage are complete. Schema entries are grouped by table; each column follows schemaColumnFormat. Older messages and supplemental column metadata may be omitted for input budget. Omitted metadata does not mean a relationship is unsupported. Never invent table columns or lose existing facts, unresolved instructions, or relationship requests. Ask for clarification if needed."
        }, Json);

        var input = Serialize();
        if (input.Length > budget)
            throw new ValidationException("The current draft and instruction exceed the configured AI input budget. Shorten the new instruction or split this into smaller intakes. No facts were truncated and your saved draft is unchanged.");

        foreach (var table in tables.OrderByDescending(t => requiredTables.Contains(t.Key))
            .ThenByDescending(t => string.Equals(t.Key, "Submissions.Submission", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(t => newMessage.Contains(t.Key, StringComparison.OrdinalIgnoreCase)
                || newMessage.Contains(t.Key[(t.Key.LastIndexOf('.') + 1)..], StringComparison.OrdinalIgnoreCase)))
        {
            includedSchema[table.Key] = table.Select(f => new object[] { f.ColumnName, f.DataType, f.MaxLength, f.IsNullable }).ToArray();
            var candidate = Serialize();
            if (candidate.Length <= budget) input = candidate;
            else
            {
                includedSchema.Remove(table.Key);
                if (requiredTables.Contains(table.Key))
                    throw new ValidationException("The draft's requested relationship metadata exceeds the configured AI input budget. Split this into smaller intakes. Your saved draft is unchanged.");
            }
        }

        foreach (var message in history.Reverse())
        {
            messages.Insert(0, message);
            var candidate = Serialize();
            if (candidate.Length <= budget) input = candidate;
            else { messages.RemoveAt(0); break; }
        }
        return input;
    }
}
