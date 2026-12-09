using System.Net;

namespace NuRavenCorpLLM.Infrastructure.External;

public sealed class ResilientHttpHandler : DelegatingHandler
{
    private static readonly HttpStatusCode[] RetryableStatusCodes =
    {
        HttpStatusCode.RequestTimeout,
        HttpStatusCode.TooManyRequests,
        HttpStatusCode.BadGateway,
        HttpStatusCode.ServiceUnavailable,
        HttpStatusCode.GatewayTimeout
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        const int maxAttempts = 3;
        var delay = TimeSpan.FromMilliseconds(250);
        var bufferedContent = request.Content is null
            ? null
            : await request.Content.ReadAsByteArrayAsync(cancellationToken);

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));
            using var outboundRequest = CloneRequest(request, bufferedContent);

            try
            {
                var response = await base.SendAsync(outboundRequest, timeoutCts.Token);
                if (!RetryableStatusCodes.Contains(response.StatusCode) || attempt == maxAttempts)
                {
                    return response;
                }

                response.Dispose();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && attempt < maxAttempts)
            {
                // Retry transient network and timeout failures.
            }

            await Task.Delay(delay, cancellationToken);
            delay = delay + delay;
        }

        throw new HttpRequestException($"HTTP request failed after {maxAttempts} attempts.");
    }

    private static HttpRequestMessage CloneRequest(HttpRequestMessage request, byte[]? bufferedContent)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri)
        {
            Version = request.Version,
            VersionPolicy = request.VersionPolicy
        };

        foreach (var header in request.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (bufferedContent is not null)
        {
            var content = new ByteArrayContent(bufferedContent);
            foreach (var contentHeader in request.Content!.Headers)
            {
                content.Headers.TryAddWithoutValidation(contentHeader.Key, contentHeader.Value);
            }

            clone.Content = content;
        }

        foreach (var option in request.Options)
        {
            clone.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);
        }

        return clone;
    }
}
