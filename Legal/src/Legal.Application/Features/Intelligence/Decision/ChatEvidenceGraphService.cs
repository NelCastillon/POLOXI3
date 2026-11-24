using Legal.Application.Abstractions.Persistence;
using Legal.Application.Features.Intelligence.Decision.Media;

namespace Legal.Application.Features.Intelligence.Decision;

public sealed class ChatEvidenceGraphService(IEvidenceWorkspaceRepository workspaceRepository, ILegalDocumentCorpusRepository corpus, IMediaEvidenceRepository mediaRepository, IChatEvidenceGraphRepository graphs)
{
    public async Task<ChatEvidenceGraph> GroundAsync(Guid tenant, Guid actor, Guid matter, Guid conversation, bool privileged, IReadOnlyList<PoloxiEvidenceDto> runEvidence, CancellationToken token)
    {
        var workspace = await workspaceRepository.GetAsync(tenant, actor, matter, privileged, token);
        var passages = new List<LegalDocumentPassageDto>();
        foreach (var version in workspace.Documents.SelectMany(d => d.Versions)) passages.AddRange(await corpus.GetDocumentPassagesAsync(tenant, version.LegalDocumentVersionId, token));
        var assets = await mediaRepository.GetAssetsAsync(tenant, matter, token);
        var versions = new List<MediaAssetVersion>(); var timeline = new List<MediaTimelineEntry>();
        foreach (var asset in assets)
        {
            var current = await mediaRepository.GetVersionsAsync(tenant, asset.MediaAssetId, token); versions.AddRange(current);
            foreach (var v in current) timeline.AddRange(await mediaRepository.GetTimelineAsync(tenant, matter, v.MediaAssetVersionId, token));
        }
        var graph = ChatEvidenceGraphProjection.Build(workspace, passages, assets, versions, timeline, runEvidence);
        await graphs.SaveAsync(tenant, actor, conversation, graph, token);
        return graph;
    }
}
