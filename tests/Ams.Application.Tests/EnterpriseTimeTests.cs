using System.Text.Json;
using System.Text.Json.Serialization;
using Ams.Application.Common.Time;
using Xunit;

namespace Ams.Application.Tests;

public sealed class EnterpriseTimeTests
{
    [Fact]
    public void BusinessDate_UsesTenantCalendarAcrossUtcMidnightAndDst()
    {
        Assert.Equal(new DateOnly(2025, 12, 31), EnterpriseTime.BusinessDate(new(2026, 1, 1, 0, 30, 0, DateTimeKind.Utc), "America/New_York"));
        Assert.Equal(new DateOnly(2026, 1, 1), EnterpriseTime.BusinessDate(new(2026, 1, 1, 0, 30, 0, DateTimeKind.Utc), null));
        Assert.Equal(new DateOnly(2026, 3, 8), EnterpriseTime.BusinessDate(new(2026, 3, 8, 7, 30, 0, DateTimeKind.Utc), "America/New_York"));
        Assert.Throws<TimeZoneNotFoundException>(() => EnterpriseTime.BusinessDate(DateTime.UtcNow, "invalid-zone"));
    }
    [Fact]
    public void NullableUtc_PreservesNullAndNormalizesOffsets()
    {
        Assert.Equal("{\"At\":null}", JsonSerializer.Serialize(new NullableTimestamp()));
        Assert.Null(JsonSerializer.Deserialize<NullableTimestamp>("{\"At\":null}")!.At);
        Assert.Equal(new DateTime(2026, 1, 1, 5, 30, 0, DateTimeKind.Utc), JsonSerializer.Deserialize<NullableTimestamp>("{\"At\":\"2026-01-01T00:30:00-05:00\"}")!.At);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<NullableTimestamp>("{\"At\":\"2026-01-01T00:30:00\"}"));
    }

    private sealed class NullableTimestamp
    {
        [JsonConverter(typeof(NullableStoredUtcJsonConverter))] public DateTime? At { get; set; }
    }
    [Fact]
    public void StoredUtc_FormatsExplicitlyWithoutServerTimezone()
    {
        var value = new Timestamp { At = new DateTime(2026, 1, 1, 0, 30, 0, DateTimeKind.Unspecified) };
        Assert.Contains("Z", JsonSerializer.Serialize(value));
        var display = EnterpriseTime.ForDisplay(value.At, EnterpriseTime.ResolveZone("America/New_York", "UTC"));
        Assert.Equal(new DateTime(2025, 12, 31, 19, 30, 0), display.DateTime);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Timestamp>("{\"At\":\"2026-01-01T00:30:00\"}"));
        Assert.Equal(DateTimeKind.Utc, JsonSerializer.Deserialize<Timestamp>("{\"At\":\"2026-01-01T00:30:00-05:00\"}")!.At.Kind);
    }

    [Fact]
    public void LocalTime_RejectsDstGapsAndAmbiguityAndCalculatesDayBounds()
    {
        var zone = EnterpriseTime.ResolveZone("America/New_York", null);
        Assert.Throws<ArgumentException>(() => EnterpriseTime.LocalToUtc(new(2026, 3, 8, 2, 30, 0), zone));
        Assert.Throws<ArgumentException>(() => EnterpriseTime.LocalToUtc(new(2026, 11, 1, 1, 30, 0), zone));
        var spring = EnterpriseTime.DayBounds(new(2026, 3, 8), zone);
        var fall = EnterpriseTime.DayBounds(new(2026, 11, 1), zone);
        Assert.Equal(23, (spring.EndUtc - spring.StartUtc).TotalHours);
        Assert.Equal(25, (fall.EndUtc - fall.StartUtc).TotalHours);
        Assert.Equal("UTC", EnterpriseTime.ResolveZone(null, null).Id);
        Assert.Throws<TimeZoneNotFoundException>(() => EnterpriseTime.ResolveZone("invalid-zone", "UTC"));
    }

    private sealed class Timestamp
    {
        [JsonConverter(typeof(StoredUtcJsonConverter))] public DateTime At { get; set; }
    }
}
