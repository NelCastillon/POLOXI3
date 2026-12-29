using System.Text;
using Ams.Infrastructure.Services;
using Xunit;

namespace Ams.Application.Tests;

public sealed class CertificatePdfRendererTests
{
    [Fact]
    public async Task Renderer_RejectsEmptyOversizedAndCancelledInput()
    {
        var renderer = new CertificatePdfRenderer();
        await Assert.ThrowsAsync<InvalidOperationException>(() => renderer.RenderAsync(""));
        await Assert.ThrowsAsync<InvalidOperationException>(() => renderer.RenderAsync(new string('x', 2_000_001)));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => renderer.RenderAsync("<p>Certificate</p>", cancellation.Token));
    }

    [SqlIntegrationFact]
    public async Task Renderer_ProducesPdfFromInlineHtmlWithoutExternalResources()
    {
        var pdf = await new CertificatePdfRenderer().RenderAsync("<!doctype html><html><body><h1>Explicit test certificate</h1><img src='http://127.0.0.1:1/blocked' /><script>throw new Error('Scripts must not execute');</script></body></html>");
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));
        Assert.True(pdf.Length > 1000);
    }
}
