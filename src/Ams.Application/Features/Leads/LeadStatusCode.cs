namespace Ams.Application.Features.Leads;

public static class LeadStatusCode
{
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
