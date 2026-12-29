namespace Ams.Application.Abstractions.Services;

public interface ICertificatePdfRenderer
{
    Task<byte[]> RenderAsync(string html, CancellationToken cancellationToken = default);
}
