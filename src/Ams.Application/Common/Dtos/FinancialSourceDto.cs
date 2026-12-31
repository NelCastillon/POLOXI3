namespace Ams.Application.Common.Dtos;

public sealed class FinancialSourceDto
{
    public Guid TenantId { get; set; }
    public Guid SourceId { get; set; }
    public int LinkedDocumentCount { get; set; }
    public Guid? PaymentId { get; set; }
    public Guid? PolicyBindTransactionId { get; set; }
    public Guid? PolicyId { get; set; }
    public string? PolicyNumber { get; set; }
    public string SourceKind { get; set; } = string.Empty;
    public string? SourceStatus { get; set; }
    public decimal? Amount { get; set; }
    public decimal? RelatedAmount { get; set; }
    public string? CurrencyCode { get; set; }
    public Guid? JournalEntryId { get; set; }
    public string? EntryNumber { get; set; }
    public string? ControlStatus { get; set; }
    public string? Review { get; set; }
    public bool IsCommission { get; set; }
}
