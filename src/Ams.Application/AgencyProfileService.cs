using Ams.Application.Abstractions.Persistence;
using Ams.Application.Abstractions.Services;
using Ams.Application.Common.Dtos;
using Ams.Application.Features.Agency;

namespace Ams.Application;

public sealed class AgencyProfileService : IAgencyProfileService
{
    private readonly IAgencyProfileRepository _repository;
    public AgencyProfileService(IAgencyProfileRepository repository) => _repository = repository;
    public Task<AgencyProfileDto?> GetByTenantIdAsync(Guid tenantId, CancellationToken cancellationToken = default) => _repository.GetByTenantIdAsync(tenantId, cancellationToken);
    public Task UpdateAsync(Guid tenantId, UpdateAgencyProfileRequest request, CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty) throw new System.ComponentModel.DataAnnotations.ValidationException("Tenant is required.");
        if (!string.IsNullOrWhiteSpace(request.Npn) || !string.IsNullOrWhiteSpace(request.AddressLine2))
            throw new System.ComponentModel.DataAnnotations.ValidationException("NPN and address line 2 are not supported by the agency profile schema.");
        if (!string.IsNullOrWhiteSpace(request.DomicileState) && request.DomicileState != request.StateProvince)
            throw new System.ComponentModel.DataAnnotations.ValidationException("The agency profile has one state field; domicile state must match headquarters state.");
        ValidateText(request.AgencyName, 200, "Agency name", true);
        ValidateText(request.Email, 200, "Email", true);
        ValidateText(request.Phone, 20, "Phone", true);
        ValidateText(request.AddressLine1, 255, "Address", true);
        ValidateText(request.City, 100, "City", true);
        ValidateText(request.StateProvince, 50, "State", true);
        ValidateText(request.PostalCode, 10, "Postal code", true);
        ValidateText(request.DbaName, 255, "DBA");
        ValidateText(request.Fein, 50, "Tax ID");
        ValidateText(request.EntityType, 100, "Entity type");
        ValidateText(request.LicenseNumber, 100, "License number");
        ValidateText(request.CountryCode, 100, "Country");
        ValidateText(request.Website, 500, "Website");
        ValidateText(request.EoCarrier, 200, "E&O carrier");
        ValidateText(request.EoPolicyNumber, 100, "E&O policy number");
        ValidateText(request.Locale, 20, "Locale", true);
        ValidateText(request.CurrencyCode, 10, "Currency", true);
        ValidateText(request.TimeZoneId, 100, "Time zone", true);
        if (!new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(request.Email))
            throw new System.ComponentModel.DataAnnotations.ValidationException("Enter a valid email address.");
        if (request.EoCoverageLimit is < 0)
            throw new System.ComponentModel.DataAnnotations.ValidationException("E&O coverage cannot be negative.");
        return _repository.UpdateAsync(tenantId, request, cancellationToken);
    }

    private static void ValidateText(string? value, int maximum, string label, bool required = false)
    {
        if (required && string.IsNullOrWhiteSpace(value)) throw new System.ComponentModel.DataAnnotations.ValidationException($"{label} is required.");
        if (value?.Length > maximum) throw new System.ComponentModel.DataAnnotations.ValidationException($"{label} cannot exceed {maximum} characters.");
    }
}
