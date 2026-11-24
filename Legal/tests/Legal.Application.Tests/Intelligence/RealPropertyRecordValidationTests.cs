using Legal.Application.Features.Intelligence.Decision;
using Xunit;

namespace Legal.Application.Tests.Intelligence;

public sealed class RealPropertyRecordValidationTests
{
    private static RealPropertyConfiguration Configuration(string type = "TEXT", bool required = true) => new(
        [new RealPropertySectionDto { SectionCode = "PROPERTY", Name = "Property" }],
        [new RealPropertyFieldDto { FieldCode = "FIELD", SectionCode = "PROPERTY", Name = "Field", DataType = type, IsRequired = required, MaxLength = 10 }],
        [new RealPropertyOptionDto { FieldCode = "FIELD", Code = "DB_OPTION", Name = "Database option" }]);

    private static SaveRealPropertyRecordRequest Request(params RealPropertyValueDto[] values) => new()
    {
        SectionCode = "PROPERTY", Title = "Supplied record", Values = values
    };

    [Fact]
    public void ValidSuppliedTextDoesNotRequireInventedEvidence()
    {
        Assert.Empty(RealPropertyRecordValidation.Validate(Request(new RealPropertyValueDto { FieldCode = "FIELD", TextValue = "Supplied" }), Configuration()));
    }

    [Fact]
    public void RequiredFieldsAndUnknownCrossSectionFieldsAreRejected()
    {
        var errors = RealPropertyRecordValidation.Validate(Request(new RealPropertyValueDto { FieldCode = "OTHER_SECTION", TextValue = "Value" }), Configuration());
        Assert.Contains(errors, e => e.Contains("another section"));
        Assert.Contains(errors, e => e.Contains("is required"));
    }

    [Fact]
    public void DuplicateAndOverlengthValuesAreRejected()
    {
        var errors = RealPropertyRecordValidation.Validate(Request(new() { FieldCode = "FIELD", TextValue = "Too long a value" }, new() { FieldCode = "FIELD", TextValue = "Again" }), Configuration());
        Assert.Contains(errors, e => e.Contains("only once"));
        Assert.Contains(errors, e => e.Contains("maximum 10"));
    }

    [Fact]
    public void OptionsMustComeFromDatabaseConfiguration()
    {
        Assert.Empty(RealPropertyRecordValidation.Validate(Request(new RealPropertyValueDto { FieldCode = "FIELD", TextValue = "DB_OPTION" }), Configuration("OPTION")));
        Assert.NotEmpty(RealPropertyRecordValidation.Validate(Request(new RealPropertyValueDto { FieldCode = "FIELD", TextValue = "INVENTED" }), Configuration("OPTION")));
    }

    [Fact]
    public void MultipleTypesAndTimeComponentsAreRejected()
    {
        Assert.NotEmpty(RealPropertyRecordValidation.Validate(Request(new RealPropertyValueDto { FieldCode = "FIELD", TextValue = "Text", DateValue = new DateTime(2026, 1, 1) }), Configuration()));
        Assert.NotEmpty(RealPropertyRecordValidation.Validate(Request(new RealPropertyValueDto { FieldCode = "FIELD", DateValue = new DateTime(2026, 1, 1, 12, 0, 0) }), Configuration("DATE")));
        Assert.Empty(RealPropertyRecordValidation.Validate(Request(new RealPropertyValueDto { FieldCode = "FIELD", DateValue = new DateTime(2026, 1, 1) }), Configuration("DATE")));
    }

    [Theory]
    [InlineData("99999999999999.9999", true)]
    [InlineData("100000000000000", false)]
    [InlineData("0.00001", false)]
    [InlineData("-79228162514264337593543950335", false)]
    public void DecimalValuesMatchDatabasePrecisionWithoutOverflow(string value, bool valid)
    {
        var errors = RealPropertyRecordValidation.Validate(Request(new RealPropertyValueDto { FieldCode = "FIELD", NumberValue = decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture) }), Configuration("NUMBER"));
        Assert.Equal(valid, errors.Count == 0);
    }

    [Fact]
    public void ExplicitNullPayloadsReturnErrors()
    {
        Assert.NotEmpty(RealPropertyRecordValidation.Validate(Request() with { Values = null! }, Configuration()));
        Assert.NotEmpty(RealPropertyRecordValidation.Validate(Request(new RealPropertyValueDto[] { null! }), Configuration()));
        Assert.NotEmpty(RealPropertyRecordValidation.Validate(Request(new RealPropertyValueDto { FieldCode = null!, TextValue = "Value" }), Configuration()));
    }

    [Theory]
    [InlineData("LEASE_START", "LEASE_END")]
    [InlineData("LOSS_START", "LOSS_END")]
    [InlineData("RENT_PERIOD_START", "RENT_PERIOD_END")]
    [InlineData("RIGHT_USE_START", "RIGHT_USE_END")]
    public void PairedDatesRejectReversedPeriodsButAllowUnknownEndpoints(string start, string end)
    {
        var configuration = new RealPropertyConfiguration([new() { SectionCode = "PROPERTY" }],
            [new() { FieldCode = start, SectionCode = "PROPERTY", Name = start, DataType = "DATE" }, new() { FieldCode = end, SectionCode = "PROPERTY", Name = end, DataType = "DATE" }], []);
        Assert.Contains(RealPropertyRecordValidation.Validate(Request(new() { FieldCode = start, DateValue = new(2026, 9, 1) }, new() { FieldCode = end, DateValue = new(2026, 8, 1) }), configuration), e => e.Contains("cannot precede"));
        Assert.Empty(RealPropertyRecordValidation.Validate(Request(new RealPropertyValueDto { FieldCode = start, DateValue = new(2026, 9, 1) }), configuration));
    }
}
