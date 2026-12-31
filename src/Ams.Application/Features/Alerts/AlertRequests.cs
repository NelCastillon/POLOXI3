namespace Ams.Application.Features.Alerts;

public abstract class AlertMutationRequest
{
    [System.Text.Json.Serialization.JsonIgnore]
    public Guid? TenantScope { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool PlatformAlert { get; set; }
}

public sealed class AcknowledgeAlertRequest : AlertMutationRequest
{
    public Guid?   AcknowledgedByUserId { get; set; }
    public string? Notes                { get; set; }
}

public sealed class ResolveAlertRequest : AlertMutationRequest
{
    public Guid?   ResolvedByUserId { get; set; }
    public string? Notes            { get; set; }
}

public sealed class AssignAlertRequest : AlertMutationRequest
{
    public Guid?   OwnerUserId { get; set; }
    public string? Notes       { get; set; }
}

public sealed class EscalateAlertRequest : AlertMutationRequest
{
    public string? SeverityCode { get; set; }
    public string? Notes        { get; set; }
}
