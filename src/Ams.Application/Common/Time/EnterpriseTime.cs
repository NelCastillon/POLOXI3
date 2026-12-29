using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ams.Application.Common.Time;

public static class EnterpriseTime
{
    // Use only for columns whose storage contract is explicitly UTC.
    public static DateTime FromStoredUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Unspecified => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        _ => throw new ArgumentException("A UTC storage value cannot be server-local time.", nameof(value))
    };

    public static TimeZoneInfo ResolveZone(string? userZone, string? tenantZone)
        => TimeZoneInfo.FindSystemTimeZoneById(!string.IsNullOrWhiteSpace(userZone) ? userZone : !string.IsNullOrWhiteSpace(tenantZone) ? tenantZone : "UTC");

    public static DateTimeOffset ForDisplay(DateTime storedUtc, TimeZoneInfo zone)
        => TimeZoneInfo.ConvertTime(new DateTimeOffset(FromStoredUtc(storedUtc)), zone);

    public static DateOnly BusinessDate(DateTime utc, string? tenantZone)
        => DateOnly.FromDateTime(ForDisplay(utc, ResolveZone(null, tenantZone)).DateTime);

    public static DateTimeOffset InZone(this DateTime utc, TimeZoneInfo zone) => ForDisplay(utc, zone);
    public static DateTimeOffset? InZone(this DateTime? utc, TimeZoneInfo zone) => utc.HasValue ? ForDisplay(utc.Value, zone) : null;
    public static DateTime AsStoredUtc(this DateTime utc) => FromStoredUtc(utc);

    public static DateTime LocalToUtc(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local)) throw new ArgumentException("This local time does not exist because of daylight saving time.");
        if (zone.IsAmbiguousTime(local)) throw new ArgumentException("This local time is ambiguous; an explicit offset is required.");
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    public static (DateTime StartUtc, DateTime EndUtc) DayBounds(DateOnly date, TimeZoneInfo zone)
        => (LocalToUtc(date.ToDateTime(TimeOnly.MinValue), zone), LocalToUtc(date.AddDays(1).ToDateTime(TimeOnly.MinValue), zone));
}

public sealed class StoredUtcJsonConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.GetString() ?? throw new JsonException("A timestamp is required.");
        if (!text.EndsWith('Z') && !(text.Length >= 6 && (text[^6] == '+' || text[^6] == '-') && text[^3] == ':'))
            throw new JsonException("Timestamp must include Z or an explicit UTC offset.");
        if (!reader.TryGetDateTimeOffset(out var value)) throw new JsonException("Invalid timestamp.");
        return value.UtcDateTime;
    }

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
        => writer.WriteStringValue(EnterpriseTime.FromStoredUtc(value));
}

public sealed record TimeContextDto(string? UserTimeZoneId, string? TenantTimeZoneId);

public sealed class NullableStoredUtcJsonConverter : JsonConverter<DateTime?>
{
    private readonly StoredUtcJsonConverter _converter = new();
    public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType == JsonTokenType.Null ? null : _converter.Read(ref reader, typeof(DateTime), options);
    public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
    {
        if (value.HasValue) _converter.Write(writer, value.Value, options);
        else writer.WriteNullValue();
    }
}
