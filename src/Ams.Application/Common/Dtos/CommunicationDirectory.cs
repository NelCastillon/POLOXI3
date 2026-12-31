namespace Ams.Application.Common.Dtos;

public sealed record CommunicationChoice(string Kind, string Label, string? Key, string? Channel, string? Body);

public sealed class CommunicationDirectory
{
    public List<CommunicationChoice> Choices { get; init; } = [];
    public string[] Values(string kind) => Choices.Where(x => x.Kind == kind).Select(x => x.Label).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    public string Actor => Values("Actor").SingleOrDefault() ?? string.Empty;
    public IEnumerable<CommunicationChoice> Templates(string channel) => Choices.Where(x => x.Kind == "Template" && x.Channel == channel);
}