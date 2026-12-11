using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Features.AccountNotes;

public sealed class CreateAccountNoteRequest
{
    public Guid TenantId { get; set; }
    public Guid AccountId { get; set; }
    [Required]
    public string NoteText { get; set; } = string.Empty;
    [Required, StringLength(50)]
    public string NoteTypeCode { get; set; } = "General";
    public Guid? CreatedByUserId { get; set; }
}
