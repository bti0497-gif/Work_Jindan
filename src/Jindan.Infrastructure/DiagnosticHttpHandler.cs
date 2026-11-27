using System.Diagnostics;
using Jindan.Contracts;

namespace Jindan.Infrastructure;

// Only the outcome crosses the logging boundary. Request URLs, headers and content stay in the transport.
internal sealed class DiagnosticHttpHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var timer = Stopwatch.StartNew();
        DiagnosticLog.Write("cloud", "cloud.call", "start", assembly: GetType().Assembly);
        try
        {
            var response = await base.SendAsync(request, ct).ConfigureAwait(false);
            var accepted=response.IsSuccessStatusCode || (int)response.StatusCode==308 && request.Method==HttpMethod.Put && request.RequestUri?.AbsolutePath.StartsWith("/upload/drive/",StringComparison.Ordinal)==true;
            DiagnosticLog.Write("cloud", "cloud.call", accepted ? "success" : "failure",
                accepted ? null : "CLOUD_REQUEST_REJECTED",
                ctx: new() { ["httpStatus"] = (int)response.StatusCode }, elapsedMs: timer.ElapsedMilliseconds, assembly: GetType().Assembly);
            return response;
        }
        catch (Exception error)
        {
            DiagnosticLog.Write("cloud", "cloud.call", ct.IsCancellationRequested ? "cancelled" : "failure",
                ct.IsCancellationRequested ? "CANCELLED" : "CLOUD_REQUEST_FAILED", error,
                elapsedMs: timer.ElapsedMilliseconds, assembly: GetType().Assembly);
            throw;
        }
    }
}
