using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SteamDeckProtonDb
{
    /// <summary>
    /// The server sent something the plugin refuses to use. Retrying would not help, so this is
    /// deliberately not an HttpRequestException, which the rate limiter retries.
    /// </summary>
    internal sealed class UnsafeResponseException : Exception
    {
        public UnsafeResponseException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// GET requests that only use HTTPS, including after redirects, and limit the response size.
    /// HTTP is allowed only for a server on this computer.
    /// </summary>
    internal static class SafeHttp
    {
        // Real responses are a few KB
        internal const int MaxResponseBytes = 1024 * 1024;
        internal const int MaxRedirects = 5;

        /// <summary>
        /// Creates a client for <see cref="GetAsync"/>. It must not follow redirects itself,
        /// because .NET Framework would follow one from HTTPS to HTTP.
        /// </summary>
        internal static HttpClient CreateClient()
        {
            var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(10)
            };
            client.DefaultRequestHeaders.Add("User-Agent", Constants.UserAgent);
            return client;
        }

        /// <summary>
        /// Returns the response. The content of a successful one is already in memory;
        /// the content of any other one is dropped.
        /// </summary>
        internal static async Task<HttpResponseMessage> GetAsync(HttpClient client, Uri uri, CancellationToken ct)
        {
            var allowLocalHttp = true;
            for (var redirects = 0; ; redirects++)
            {
                if (!uri.IsAbsoluteUri || (uri.Scheme != Uri.UriSchemeHttps && !(allowLocalHttp && ProtonDbUrls.IsLocalHttp(uri))))
                {
                    throw new UnsafeResponseException("Refused to send a request that does not use HTTPS.");
                }

                var response = await SendAsync(client, uri, ct).ConfigureAwait(false);
                try
                {
                    var location = response.Headers.Location;
                    if (IsRedirect((int)response.StatusCode) && location != null)
                    {
                        if (redirects >= MaxRedirects)
                        {
                            throw new UnsafeResponseException("The server redirected too many times.");
                        }

                        // Other servers must not be able to send requests to services on this computer
                        allowLocalHttp = ProtonDbUrls.IsLocalHttp(uri);
                        uri = new Uri(uri, location);
                        response.Dispose();
                        continue;
                    }

                    if (response.Content != null)
                    {
                        var body = response.IsSuccessStatusCode
                            ? await ReadLimitedAsync(response, ct).ConfigureAwait(false)
                            : new byte[0];
                        // Cancelling at the very end of the read disposes the response without failing the read
                        ct.ThrowIfCancellationRequested();
                        var buffered = new ByteArrayContent(body);
                        buffered.Headers.ContentType = response.Content.Headers.ContentType;
                        response.Content.Dispose();
                        response.Content = buffered;
                    }

                    return response;
                }
                catch
                {
                    response.Dispose();
                    throw;
                }
            }
        }

        private static async Task<HttpResponseMessage> SendAsync(HttpClient client, Uri uri, CancellationToken ct)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
            {
                if (client.DefaultRequestHeaders.UserAgent.Count == 0)
                {
                    request.Headers.TryAddWithoutValidation("User-Agent", Constants.UserAgent);
                }

                return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// True if the server says it has no data for this game. Other errors, such as 401 or 403,
        /// say nothing about the game, so they must not be cached or remove existing metadata.
        /// </summary>
        internal static bool IsNotFound(HttpResponseMessage response)
        {
            return response.StatusCode == HttpStatusCode.NotFound || response.StatusCode == HttpStatusCode.Gone;
        }

        private static bool IsRedirect(int statusCode)
        {
            return statusCode == 301 || statusCode == 302 || statusCode == 303 || statusCode == 307 || statusCode == 308;
        }

        private static async Task<byte[]> ReadLimitedAsync(HttpResponseMessage response, CancellationToken ct)
        {
            // Counted while reading, because Content-Length can be missing or wrong
            // On .NET Framework, cancelling does not interrupt a read in progress, but disposing the response does
            using (ct.Register(response.Dispose))
            {
                try
                {
                    using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var body = new MemoryStream())
                    {
                        var buffer = new byte[8192];
                        int read;
                        while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
                        {
                            if (body.Length + read > MaxResponseBytes)
                            {
                                throw new UnsafeResponseException($"The response is larger than {MaxResponseBytes} bytes.");
                            }

                            body.Write(buffer, 0, read);
                        }

                        ct.ThrowIfCancellationRequested();
                        return body.ToArray();
                    }
                }
                catch (Exception) when (ct.IsCancellationRequested)
                {
                    throw new OperationCanceledException(ct);
                }
                catch (IOException ex)
                {
                    // Same type as a failure while connecting, so that the rate limiter retries it
                    throw new HttpRequestException("The connection failed while reading the response.", ex);
                }
            }
        }
    }
}
