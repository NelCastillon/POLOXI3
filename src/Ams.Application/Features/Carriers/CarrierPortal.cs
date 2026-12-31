using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.Carriers;

public sealed record CarrierLinkRequest(
    [Required, StringLength(120)] string Kind,
    [Required, StringLength(512), Url] string Destination,
    [Required, StringLength(240, MinimumLength=8)] string Evidence);

public sealed record CarrierLinkKind(string Code, string Label);
public sealed record MarketDestination(Guid LinkId, string Label, string Destination);
public sealed record CarrierLink(Guid LinkId, Guid CarrierId, string Kind, string Destination, string Evidence, DateTime CreatedDateUtc, DateTime? VerifiedDateUtc, bool CanVerify);
public sealed record CarrierEvent(Guid CarrierId, Guid SubmissionId, string SubmissionNumber, string Source, string Channel, string Status, DateTime AtUtc);
public sealed record CarrierPortalRow(Guid CarrierId, string Name, string Registry, bool Active, int Contacts, int Appointments, int Batches, int Exceptions, DateTime? LastDownloadUtc, int Requests, int Outbound, int Inbound, int BindMessages);
public sealed record CarrierPortalReport(IReadOnlyList<CarrierPortalRow> Carriers, IReadOnlyList<CarrierLinkKind> Kinds, IReadOnlyList<CarrierLink> Links,
    int UnmappedDownloads, int? RaterConfigurations, int? ClientRequests, int? Conversations);

public interface ICarrierPortalRepository
{
    Task<IReadOnlyList<MarketDestination>> MarketLinksAsync(Guid tenant, Guid actor, Guid submission, Guid market, Guid carrier, CancellationToken ct);
    Task<CarrierPortalReport> ReadAsync(Guid tenant, Guid actor, CancellationToken ct);
    Task<IReadOnlyList<CarrierEvent>> HistoryAsync(Guid tenant, Guid actor, Guid carrier, CancellationToken ct);
    Task RequestAsync(Guid tenant, Guid actor, Guid carrier, CarrierLinkRequest request, CancellationToken ct);
    Task ChangeAsync(Guid tenant, Guid actor, Guid link, bool retire, CancellationToken ct);
    Task<string?> LaunchAsync(Guid tenant, Guid actor, Guid link, CancellationToken ct);
}
