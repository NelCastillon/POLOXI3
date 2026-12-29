using System.Reflection;
using Ams.Web.Components.Pages;
using Ams.Web.Services;
using Xunit;

namespace Ams.Application.Tests;

public sealed class ProposalDeliveryMonitorFormattingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NullableTimestampUsesTimezoneFormatterWithoutRecursion(bool hasValue)
    {
        using var temporal = new EnterpriseTimeDisplay(new ApiClient(new HttpClient()), null!);
        var component = new ProposalDeliveryMonitor();
        typeof(ProposalDeliveryMonitor).GetProperty("Temporal", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
            .SetValue(component, temporal);
        var formatter = typeof(ProposalDeliveryMonitor).GetMethod("FormatDate", BindingFlags.Instance | BindingFlags.NonPublic,
            null, [typeof(DateTime?)], null)!;
        DateTime? timestamp = hasValue ? new DateTime(2026, 6, 1, 15, 30, 0, DateTimeKind.Utc) : null;

        var result = Assert.IsType<string>(formatter.Invoke(component, [timestamp]));

        Assert.Equal(timestamp.HasValue ? temporal.Format(timestamp.Value, "g") : "-", result);
    }
}
