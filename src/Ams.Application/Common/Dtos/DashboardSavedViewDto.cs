using System.ComponentModel.DataAnnotations;

namespace Ams.Application.Common.Dtos;

public sealed record DashboardSavedViewDto(string ViewName, string FilterCode, string SortCode, string LayoutCode, string SearchTerm);

public sealed record SaveDashboardViewRequest(
    [property: Required, StringLength(80)] string ViewName,
    [property: Required, StringLength(32)] string FilterCode,
    [property: Required, StringLength(32)] string SortCode,
    [property: Required, StringLength(32)] string LayoutCode,
    [property: StringLength(160)] string? SearchTerm);
