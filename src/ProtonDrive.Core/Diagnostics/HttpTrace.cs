using System.Diagnostics;

namespace NSkyLabs.ProtonDrive.Core.Diagnostics;

/// <summary>
/// Reports one line per HTTP request (method, URL, status, duration) to <see cref="ProtonDriveOptions.HttpLog"/>, and
/// with <see cref="ProtonDriveOptions.HttpLogHeaders"/> the request headers, credentials redacted. Never logs bodies.
/// </summary>
internal sealed class HttpTrace(Action<string>? log, bool includeHeaders)
{
    private static readonly HashSet<string> SecretHeaders = new(StringComparer.OrdinalIgnoreCase) { "Authorization", "x-pm-uid", "Cookie" };

    /// <summary>Traces nothing.</summary>
    public static HttpTrace Off { get; } = new(null, false);

    public static HttpTrace For(ProtonDriveOptions options) => options.HttpLog is null ? Off : new(options.HttpLog, options.HttpLogHeaders);

    /// <summary>
    /// The known credential headers, and any header whose name mentions a token (such as the SDK's
    /// <c>pm-storage-token</c> on block uploads and downloads).
    /// </summary>
    internal static bool IsSecret(string headerName) =>
        SecretHeaders.Contains(headerName) || headerName.Contains("token", StringComparison.OrdinalIgnoreCase);

    public async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        CancellationToken cancellationToken)
    {
        if (log is null)
        {
            return await send(request, cancellationToken).ConfigureAwait(false);
        }

        if (includeHeaders)
        {
            foreach (var (name, values) in request.Headers)
            {
                var shown = IsSecret(name) ? "<redacted>" : string.Join(" | ", values);
                log($"  {name}: {shown}");
            }
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var response = await send(request, cancellationToken).ConfigureAwait(false);
            log($"{request.Method} {request.RequestUri} -> {(int)response.StatusCode} ({stopwatch.ElapsedMilliseconds} ms)");
            return response;
        }
        catch (Exception ex)
        {
            log($"{request.Method} {request.RequestUri} -> {ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }

    public void Note(string message) => log?.Invoke(message);
}
