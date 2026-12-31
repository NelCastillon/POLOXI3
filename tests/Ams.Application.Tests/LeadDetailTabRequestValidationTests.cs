using System.ComponentModel.DataAnnotations;
using Ams.Application.Features.LeadActivities;
using Ams.Application.Features.Leads;
using Xunit;

namespace Ams.Application.Tests;

public sealed class LeadDetailTabRequestValidationTests
{
    [Fact]
    public void Activity_RequiresExplicitTypeOnCreateAndEdit()
    {
        Assert.Single(Validate(new CreateLeadActivityRequest { Subject = "Review" }));
        Assert.Single(Validate(new UpdateLeadActivityRequest { Subject = "Review" }));
    }

    [Theory]
    [InlineData(0, 2000, true)]
    [InlineData(1440, 2000, true)]
    [InlineData(-1, 1, false)]
    [InlineData(1441, 1, false)]
    [InlineData(30, 2001, false)]
    public void Activity_CreateAndEditEnforceSameLimits(int minutes, int length, bool valid)
    {
        var notes = new string('x', length);
        var create = new CreateLeadActivityRequest { ActivityTypeCode = "Call", Subject = "Review", DurationMinutes = minutes, Notes = notes, IsCompleted = true };
        var edit = new UpdateLeadActivityRequest { ActivityTypeCode = create.ActivityTypeCode, Subject = create.Subject, DurationMinutes = minutes, Notes = notes, IsCompleted = true };
        Assert.Equal(valid, Validate(create).Count == 0);
        Assert.Equal(valid, Validate(edit).Count == 0);
    }

    [Fact]
    public void Contact_ValidatesOnlyContactFields()
    {
        var request = new CreateLeadContactRequest
        {
            FirstName = "Alex",
            LastName = "Morgan",
            Email = "alex@example.com",
            Phone = "(555) 555-0100"
        };

        Assert.Empty(Validate(request));
    }

    [Theory]
    [MemberData(nameof(InvalidPopupRequests))]
    public void PopupRequest_RejectsItsOwnMissingRequiredFields(object request)
    {
        Assert.NotEmpty(Validate(request));
    }

    public static TheoryData<object> InvalidPopupRequests => new()
    {
        new CreateLeadContactRequest(),
        new CreateLeadInterestLineRequest { LineOfBusiness = string.Empty, Priority = string.Empty },
        new CreateLeadActivityRequest { ActivityTypeCode = string.Empty, Subject = string.Empty },
        new CreateLeadCommunicationRequest
        {
            Channel = string.Empty,
            Subject = string.Empty,
            Preview = string.Empty,
            Direction = string.Empty,
            DeliveryStatus = string.Empty,
            EngagementStatus = string.Empty
        },
        new CreateLeadCampaignEnrollmentRequest
        {
            CampaignName = string.Empty,
            CampaignType = string.Empty,
            Segment = string.Empty,
            Status = string.Empty
        },
        new CreateLeadDocumentRequest
        {
            FileName = string.Empty,
            Extension = string.Empty,
            Category = string.Empty
        }
    };

    private static IReadOnlyList<ValidationResult> Validate(object instance)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(instance, new ValidationContext(instance), results, validateAllProperties: true);
        return results;
    }
}
