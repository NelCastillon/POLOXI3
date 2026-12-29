using Ams.Application.Abstractions.Services;
using Microsoft.Playwright;

namespace Ams.Infrastructure.Services;

public sealed class CertificatePdfRenderer : ICertificatePdfRenderer
{
    private static readonly SemaphoreSlim RenderGate = new(2);

    public async Task<byte[]> RenderAsync(string html, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(html) || html.Length > 2_000_000) throw new InvalidOperationException("Certificate HTML must be nonempty and no larger than 2 MB.");
        await RenderGate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true, Timeout = 30_000 });
            await using var context = await browser.NewContextAsync(new() { JavaScriptEnabled = false, AcceptDownloads = false, ServiceWorkers = ServiceWorkerPolicy.Block });
            await context.RouteAsync("**/*", route => route.AbortAsync());
            using var registration = cancellationToken.Register(() => _ = browser.CloseAsync());
            var page = await context.NewPageAsync();
            await page.SetContentAsync(html, new() { Timeout = 30_000, WaitUntil = WaitUntilState.Load });
            var pdf = await page.PdfAsync(new() { Format = "Letter", PrintBackground = true, PreferCSSPageSize = true });
            cancellationToken.ThrowIfCancellationRequested();
            return pdf;
        }
        finally { RenderGate.Release(); }
    }
}
