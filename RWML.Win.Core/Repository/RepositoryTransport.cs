// ============================================================
// 文件：RWML.Win.Core/Repository/RepositoryTransport.cs
// 职责：为目录客户端提供仅限 HTTPS 的 GET 传输层，逐跳校验重定向并为每次读取施加超时。
// ============================================================

using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;

namespace Rwml.Win.Core.Repository;

/// <summary>
/// 目录客户端使用的 HTTPS GET 传输层。重定向被逐跳手动跟随，
/// 以便对每一个跳转目标复用同一套“仅允许 HTTPS”的校验规则。
/// </summary>
internal sealed class RepositoryTransport : IDisposable
{
    /// <summary>请求时发送的 User-Agent 标识。</summary>
    public const string UserAgent = "RWML-Extension-Browser/1.0";
    /// <summary>允许跟随的最大重定向次数，超过即报错。</summary>
    public const int MaxRedirects = 5;

    private readonly HttpClient _client;

    /// <summary>创建传输层：关闭自动重定向与自动解压，并注册优先 IPv4 的连接回调。</summary>
    public RepositoryTransport()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            AutomaticDecompression = DecompressionMethods.None,
            ConnectCallback = ConnectPreferIpv4Async,
        };
        _client = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    /// <summary>
    /// .NET prefers IPv6 by default. When a catalog host resolves to an unreachable IPv6 address,
    /// the request stalls until the timeout; WinHTTP/PowerShell falls back to IPv4 immediately.
    /// Try IPv4 first and only fall back to IPv6 when IPv4 cannot be reached.
    /// </summary>
    private static async ValueTask<Stream> ConnectPreferIpv4Async(
        SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is SocketException or ArgumentException)
        {
            throw new HttpRequestException("Cannot resolve " + context.DnsEndPoint.Host);
        }

        var ordered = addresses
            .OrderBy(address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .ToArray();
        Exception? last = null;
        foreach (var address in ordered)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(address, context.DnsEndPoint.Port, cancellationToken)
                    .ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception failure)
            {
                socket.Dispose();
                last = failure;
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        if (last is not null)
        {
            throw last;
        }

        throw new HttpRequestException("No reachable address for " + context.DnsEndPoint.Host);
    }

    public async Task<Response> GetAsync(Uri target, string accept, int readMillis,
        CancellationToken cancellationToken = default)
    {
        var uri = target;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            RepositoryConfig.RequireHttps(uri, "The repository");
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("Accept", accept);
            var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(readMillis);
            HttpResponseMessage response;
            try
            {
                response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                timeout.Dispose();
                throw new RepositoryException("The extension repository did not respond within "
                    + readMillis / 1000 + " seconds");
            }
            catch (HttpRequestException failure)
            {
                timeout.Dispose();
                throw new RepositoryException("Cannot reach " + uri + ": " + failure.Message, failure);
            }
            catch
            {
                timeout.Dispose();
                throw;
            }

            var status = (int)response.StatusCode;
            if (IsRedirect(status))
            {
                var location = response.Headers.Location;
                response.Dispose();
                timeout.Dispose();
                if (location is null)
                {
                    throw new RepositoryException("The extension repository returned HTTP " + status
                        + " without a redirect address");
                }

                Uri next;
                try
                {
                    next = location.IsAbsoluteUri ? location : new Uri(uri, location);
                }
                catch (UriFormatException invalid)
                {
                    throw new RepositoryException(
                        "The extension repository returned an invalid redirect: " + location, invalid);
                }

                RepositoryConfig.RequireHttps(next, "The repository");
                uri = next;
                continue;
            }

            // Stop the header timeout now that the response exists; body reads enforce their own
            // per-read timeout so large archives are not cancelled halfway through.
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            Stream body;
            try
            {
                body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                response.Dispose();
                timeout.Dispose();
                throw;
            }

            return new Response(status, uri, response.Content.Headers.ContentLength ?? -1, body,
                response, timeout);
        }

        throw new RepositoryException("The extension repository redirected more than "
            + MaxRedirects + " times");
    }

    /// <summary>Reads one chunk with the same per-read timeout the JVM host uses.</summary>
    public static async Task<int> ReadAsync(Stream stream, byte[] buffer, int readMillis,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(readMillis);
        try
        {
            return await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new RepositoryException("The download timed out after " + readMillis / 1000 + " seconds");
        }
    }

    private static bool IsRedirect(int status) =>
        status is 301 or 302 or 303 or 307 or 308;

    public void Dispose() => _client.Dispose();

    internal sealed class Response : IDisposable
    {
        private readonly HttpResponseMessage _message;
        private readonly CancellationTokenSource _timeout;

        public Response(int status, Uri uri, long contentLength, Stream body,
            HttpResponseMessage message, CancellationTokenSource timeout)
        {
            Status = status;
            Uri = uri;
            ContentLength = contentLength;
            Body = body;
            _message = message;
            _timeout = timeout;
        }

        public int Status { get; }

        public Uri Uri { get; }

        public long ContentLength { get; }

        public Stream Body { get; }

        public void Dispose()
        {
            try
            {
                Body.Dispose();
            }
            finally
            {
                _message.Dispose();
                _timeout.Dispose();
            }
        }
    }
}
