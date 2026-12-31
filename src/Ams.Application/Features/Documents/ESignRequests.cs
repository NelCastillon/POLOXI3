using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.Documents;

public sealed record SendESignRequest(
    Guid TenantId,
    Guid DocumentId,
    Guid? PolicyId,
    [property: Required, StringLength(200)] string SignerName,
    [property: Required, StringLength(254), EmailAddress] string SignerEmail,
    DateTime DueDate,
    [property: Required, StringLength(50)] string Priority,
    [property: StringLength(2000)] string? Message,
    [property: Required, StringLength(200)] string IdempotencyKey,
    Guid? RequestedByUserId = null);

public sealed record VoidESignRequest(
    Guid TenantId,
    Guid ESignRequestId,
    [property: StringLength(1000)] string? VoidReason,
    Guid? ModifiedByUserId = null);

public sealed record ProcessDocuSignCallbackRequest(Guid TenantId, string Payload, string Signature);
