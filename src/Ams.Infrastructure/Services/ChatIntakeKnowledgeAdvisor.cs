using Ams.Application.Abstractions.Services;
using Ams.Application.Features.ChatIntake;
using Ams.Knowledge.Contracts.Mappings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;

namespace Ams.Infrastructure.Services;

public sealed class ChatIntakeKnowledgeAdvisor(IServiceProvider services, IConfiguration configuration) : IChatIntakeKnowledgeAdvisor
{
    public async Task<IReadOnlyList<ChatIntakeKnowledgeAdvice>> GetAdviceAsync(Guid tenantId, ChatIntakeFacts facts, CancellationToken ct)
    {
        var mappings = services.GetService<IExternalMappingService>();
        var sourceCode = configuration["Knowledge:ChatIntake:SourceSystemTypeCode"];
        if (mappings is null || string.IsNullOrWhiteSpace(sourceCode)) return [];
        var advice = new List<ChatIntakeKnowledgeAdvice>();
        foreach (var coverage in facts.LinesOfBusiness.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var mapped = await mappings.ResolveMappingAsync(new ExternalMappingRequest(tenantId, sourceCode, null, null,
                coverage, "Submissions.Submission.LineOfBusiness", null, facts.State, null, DateTime.UtcNow), ct);
            if (mapped is { IsApproved: true })
                advice.Add(new("Submissions.Submission.LineOfBusiness", mapped.ConceptId, mapped.ConceptCode,
                    mapped.PreferredLabel, mapped.ConceptVersionNumber, mapped.Confidence));
        }
        foreach (var request in facts.RelationshipRequests)
        {
            foreach (var value in (request.Values ?? []).Take(20).Where(value => !string.IsNullOrWhiteSpace(value.Value)))
            {
                var path = $"{request.TableName}.{value.Key}";
                var mapped = await mappings.ResolveMappingAsync(new ExternalMappingRequest(tenantId, sourceCode, null, null,
                    value.Value!, path, null, facts.State, null, DateTime.UtcNow), ct);
                if (mapped is { IsApproved: true })
                    advice.Add(new(path, mapped.ConceptId, mapped.ConceptCode, mapped.PreferredLabel,
                        mapped.ConceptVersionNumber, mapped.Confidence));
            }
        }
        return advice;
    }
}
