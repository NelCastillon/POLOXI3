namespace Ams.Application.Features.Leads;

public static class LeadStatusCode
{
    public static string? ConversionBlockedReason(bool hasConversion, string? status, string? stage)
    {
        var statusCode = FromStage(status);
        var stageCode = FromStage(stage);
        if (hasConversion || statusCode == "CONVERTED" || stageCode == "CONVERTED")
            return "This lead is already converted.";
        if (statusCode == "DISQUALIFIED" || stageCode == "DISQUALIFIED")
            return "Reopen this disqualified lead before converting it.";
        return null;
    }

    public static string? FromStage(string? stage)
        => stage?.Trim().ToUpperInvariant() switch
        {
            null or "" => null,
            "OPEN" => "NEW",
            "CONTACTED" => "WORKING",
            "LOST" or "CLOSED" => "DISQUALIFIED",
            "WON" => "CONVERTED",
            var code => code
        };
}
