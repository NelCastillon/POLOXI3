using System.Text.Json.Serialization;
using Ams.Application.Common.Time;

namespace Ams.Application.Common.Dtos;

public sealed record CommissionFinanceOptionDto(string GroupCode, string Code, string Label);

public sealed record CommissionFinanceLinkDto(string Kind, Guid EntityId, string Label, string? StatusCode);

public sealed record CommissionStatementItemDto(Guid StatementItemId, Guid TenantId, Guid StatementId, Guid? TransactionId, Guid? CommissionPayableId, Guid? ClawbackId, decimal GrossAmount, decimal ClawbackAmount, decimal NetAmount, [property: JsonConverter(typeof(StoredUtcJsonConverter))] DateTime CreatedDateUtc, Guid? CreatedByUserId, [property: JsonConverter(typeof(NullableStoredUtcJsonConverter))] DateTime? ModifiedDateUtc, Guid? ModifiedByUserId, bool IsDeleted, string SourceLabel);
