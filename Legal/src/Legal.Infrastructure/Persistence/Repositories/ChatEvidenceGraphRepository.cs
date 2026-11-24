using Dapper;
using Legal.Application.Abstractions.Persistence;
using Legal.Application.Features.Intelligence.Decision;

namespace Legal.Infrastructure.Persistence.Repositories;

public sealed class ChatEvidenceGraphRepository(ISqlConnectionFactory factory) : IChatEvidenceGraphRepository
{
    public async Task SaveAsync(Guid tenantId, Guid actorId, Guid conversationId, ChatEvidenceGraph graph, CancellationToken token = default)
    {
        graph.Validate();
        using var c = await factory.CreateOpenConnectionAsync(token);
        using var t = c.BeginTransaction();
        try
        {
            if (await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM POLOXI.Legal_DecisionMatter WHERE TenantId=@Tenant AND DecisionMatterId=@Matter AND IsDeleted=0", new { Tenant = tenantId, Matter = graph.MatterId }, t, cancellationToken: token)) != 1)
                throw new UnauthorizedAccessException("Graph matter is unavailable in this tenant.");
            if (await c.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM POLOXI.Legal_ChatJudzMessage WHERE ConversationId=@Conversation AND IsDeleted=0 AND (TenantId<>@Tenant OR CreatedByUserId<>@Actor OR MatterId<>@Matter)", new { Conversation = conversationId, Tenant = tenantId, Actor = actorId, Matter = graph.MatterId }, t, cancellationToken: token)) > 0)
                throw new UnauthorizedAccessException("Conversation does not belong to this actor and matter scope.");
            await c.ExecuteAsync(new CommandDefinition("INSERT POLOXI.Legal_ChatEvidenceGraph(GraphId,ConversationId,DecisionMatterId,TenantId,CreatedByUserId) VALUES(@Graph,@Conversation,@Matter,@Tenant,@Actor)", new { Graph = graph.GraphId, Conversation = conversationId, Matter = graph.MatterId, Tenant = tenantId, Actor = actorId }, t, cancellationToken: token));
            foreach (var node in graph.Nodes)
                await c.ExecuteAsync(new CommandDefinition("INSERT POLOXI.Legal_ChatEvidenceNode(GraphId,NodeKey,KindCode,SourceId,PayloadJson,TenantId,CreatedByUserId) VALUES(@Graph,@Key,@Kind,@SourceId,@PayloadJson,@Tenant,@Actor)", new { Graph = graph.GraphId, node.Key, node.Kind, node.SourceId, node.PayloadJson, Tenant = tenantId, Actor = actorId }, t, cancellationToken: token));
            foreach (var edge in graph.Edges)
                await c.ExecuteAsync(new CommandDefinition("INSERT POLOXI.Legal_ChatEvidenceEdge(GraphId,FromKey,ToKey,RelationshipCode,TenantId,CreatedByUserId) VALUES(@Graph,@From,@To,@Relationship,@Tenant,@Actor)", new { Graph = graph.GraphId, edge.From, edge.To, edge.Relationship, Tenant = tenantId, Actor = actorId }, t, cancellationToken: token));
            t.Commit();
        }
        catch { t.Rollback(); throw; }
    }
}
