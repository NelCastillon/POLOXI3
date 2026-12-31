using System.Net.Http.Json;
using Ams.Application.Common.Dtos;
using Ams.Application.Common.Models;
using Ams.Application.Features.Duplicates;

namespace Ams.Web.Services;

public sealed partial class ApiClient
{
    public Task<PagedResult<AccountDto>> LoadAccountRegisterAsync(Guid tenantId) =>
        LoadRegisterPagesAsync<AccountDto>(page => SearchAccountsAsync(tenantId, pageNumber: page, pageSize: 250), row => row.AccountId);

    public Task<PagedResult<ContactDto>> LoadContactRegisterAsync(Guid tenantId) =>
        LoadRegisterPagesAsync<ContactDto>(page => SearchContactsAsync(tenantId, pageNumber: page, pageSize: 250), row => row.ContactId);

    public Task<PagedResult<OpportunityDto>> LoadOpportunityRegisterAsync(Guid tenantId) =>
        LoadRegisterPagesAsync<OpportunityDto>(page => SearchOpportunitiesAsync(tenantId, pageNumber: page, pageSize: 250), row => row.OpportunityId);

    public Task<PagedResult<UserDto>> LoadCrmUsersAsync(Guid tenantId) =>
        LoadRegisterPagesAsync<UserDto>(page => SearchUsersAsync(tenantId, pageNumber: page, pageSize: 250), row => row.UserId);

    public Task<PagedResult<AccountTypeDto>> LoadCrmAccountTypesAsync(Guid tenantId) =>
        LoadRegisterPagesAsync<AccountTypeDto>(page => SearchAccountTypesAsync(tenantId, pageNumber: page, pageSize: 250), row => row.AccountTypeId);

    public Task<PagedResult<OpportunityStageDto>> LoadCrmStagesAsync(Guid tenantId) =>
        LoadRegisterPagesAsync<OpportunityStageDto>(page => SearchOpportunityStagesAsync(tenantId, pageNumber: page, pageSize: 250), row => row.OpportunityStageId);

    public Task<PagedResult<OpportunityForecastCategoryDto>> LoadCrmForecastCategoriesAsync(Guid tenantId) =>
        LoadRegisterPagesAsync<OpportunityForecastCategoryDto>(page => SearchOpportunityForecastCategoriesAsync(tenantId, pageNumber: page, pageSize: 250), row => row.OpportunityForecastCategoryId);

    public Task<PagedResult<DuplicateGroupDto>> LoadLeadDuplicateRegisterAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        LoadRegisterPagesAsync((int page) => SearchDuplicatesAsync(new DuplicateSearchRequest
        {
            TenantId = tenantId, EntityType = "Lead", PageNumber = page, PageSize = 250
        }, cancellationToken), (DuplicateGroupDto row) => row.GroupId);

    public Task<PagedResult<LeadDto>> LoadLeadRegisterAsync(Guid tenantId, string? searchTerm = null, CancellationToken cancellationToken = default) =>
        LoadRegisterPagesAsync((int page) => SearchLeadsAsync(tenantId, searchTerm, page, 250, cancellationToken), (LeadDto row) => row.LeadId);

    public Task<PagedResult<LeadActivityDto>> LoadLeadActivityRegisterAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        LoadRegisterPagesAsync((int page) => _httpClient.GetFromJsonAsync<PagedResult<LeadActivityDto>>(
            $"api/crm/lead-activities?tenantId={tenantId}&pageNumber={page}&pageSize=250", cancellationToken), (LeadActivityDto row) => row.ActivityId);

    private static async Task<PagedResult<T>> LoadRegisterPagesAsync<T>(Func<int, Task<PagedResult<T>?>> load, Func<T, Guid> key)
    {
        var rows = new List<T>();
        var ids = new HashSet<Guid>();
        int? total = null;
        for (var number = 1; ; number++)
        {
            var page = await load(number) ?? throw new InvalidOperationException("Missing register page. Refresh and retry.");
            total ??= page.TotalCount;
            if (page.PageNumber != number || page.TotalCount != total || page.Items.Any(row => !ids.Add(key(row))) ||
                ids.Count > total || (page.Items.Count == 0 && rows.Count < total))
                throw new InvalidOperationException("The register changed while loading. Refresh and retry.");
            rows.AddRange(page.Items);
            if (rows.Count == total) return new() { Items = rows, TotalCount = rows.Count, PageNumber = 1, PageSize = rows.Count };
        }
    }
}
