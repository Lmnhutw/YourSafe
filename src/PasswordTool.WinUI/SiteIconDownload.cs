using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace PasswordTool_WinUI;

internal sealed class SiteIconDownload(HttpClient client)
{
    private const int MaxDownloadBytes = 256 * 1024;
    private static readonly TimeSpan MarkupTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly Regex LinkTags = new("<!--[\\s\\S]*?(?:-->|\\z)|<(script|style|template)\\b[^>]*>[\\s\\S]*?(?:</\\1\\s*>|\\z)|<link\\b(?<attributes>(?:\"[^\"]*\"|'[^']*'|[^'\"<>])*)>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MarkupTimeout);
    private static readonly Regex Attributes = new("(?<name>[^\\s=/>]+)(?:\\s*=\\s*(?:\"(?<value>[^\"]*)\"|'(?<value>[^']*)'|(?<value>[^\\s>]+)))?",
        RegexOptions.CultureInvariant, MarkupTimeout);

    public static HttpClient CreateClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectCallback = ConnectPublicAsync,
        MaxResponseHeadersLength = 16,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    });

    internal static string? HostFor(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 4096 || url.Contains('\\') || url.Any(char.IsControl)
            || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme is not ("https" or "http") || !uri.IsDefaultPort || uri.UserInfo.Length != 0
            || uri.HostNameType != UriHostNameType.Dns) return null;
        try
        {
            var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
            return host.Contains('.') && !host.EndsWith(".localhost", StringComparison.Ordinal)
                && !host.EndsWith(".local", StringComparison.Ordinal) ? host : null;
        }
        catch (UriFormatException) { return null; }
    }

    public async Task<byte[]?> FetchAsync(string host,
        Func<byte[], CancellationToken, Task<byte[]?>> decode, CancellationToken cancellationToken)
    {
        var root = new UriBuilder(Uri.UriSchemeHttps, host) { Path = "/" }.Uri;
        var fallback = new Uri(root, "/favicon.ico");
        var page = await DownloadAsync(root, root, html: true, cancellationToken).ConfigureAwait(false);
        var declared = page is null ? null : FindIconLink(root, page.Value.Uri, page.Value.Bytes);
        if (declared is not null && declared != fallback
            && await DownloadIconAsync(declared).ConfigureAwait(false) is { } icon) return icon;
        return await DownloadIconAsync(fallback).ConfigureAwait(false);

        async Task<byte[]?> DownloadIconAsync(Uri uri)
        {
            var image = await DownloadAsync(root, uri, html: false, cancellationToken).ConfigureAwait(false);
            return image is null ? null : await decode(image.Value.Bytes, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<(Uri Uri, byte[] Bytes)?> DownloadAsync(Uri root, Uri uri, bool html, CancellationToken cancellationToken)
    {
        try
        {
            for (var redirects = 0; redirects <= 2 && SameOrigin(root, uri); redirects++)
            {
                using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } next)
                {
                    uri = new Uri(uri, next);
                    continue;
                }
                if (!response.IsSuccessStatusCode || (html && response.Content.Headers.ContentType?.MediaType is not ("text/html" or "application/xhtml+xml"))
                    || (!html && response.Content.Headers.ContentLength > MaxDownloadBytes)) return null;
                using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                var buffer = new byte[MaxDownloadBytes + 1];
                var length = await stream.ReadAtLeastAsync(buffer, html ? MaxDownloadBytes : buffer.Length,
                    false, cancellationToken).ConfigureAwait(false);
                if (!html && length > MaxDownloadBytes) return null;
                return (uri, buffer[..Math.Min(length, MaxDownloadBytes)]);
            }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or UriFormatException) { }
        return null;
    }

    private static Uri? FindIconLink(Uri root, Uri page, byte[] markup)
    {
        try
        {
            foreach (Match match in LinkTags.Matches(Encoding.UTF8.GetString(markup)))
            {
                string? rel = null, href = null, type = null;
                foreach (Match attribute in Attributes.Matches(match.Groups["attributes"].Value))
                {
                    var value = WebUtility.HtmlDecode(attribute.Groups["value"].Value);
                    switch (attribute.Groups["name"].Value.ToLowerInvariant())
                    {
                        case "rel": rel ??= value; break;
                        case "href": href ??= value; break;
                        case "type": type ??= value; break;
                    }
                }
                if (rel?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains("icon", StringComparer.OrdinalIgnoreCase) == true
                    && !string.IsNullOrWhiteSpace(href) && !string.Equals(type, "image/svg+xml", StringComparison.OrdinalIgnoreCase)
                    && Uri.TryCreate(page, href, out var target) && SameOrigin(root, target)
                    && !target.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) return target;
            }
        }
        catch (RegexMatchTimeoutException) { }
        return null;
    }

    private static bool SameOrigin(Uri root, Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0
        && uri.IsDefaultPort && string.Equals(uri.IdnHost, root.IdnHost, StringComparison.OrdinalIgnoreCase);

    private static async ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken).ConfigureAwait(false);
        foreach (var address in addresses.Where(IsPublic).Take(8))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                // Connect to the exact vetted address. HttpClient still verifies TLS against the hostname.
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new HttpRequestException("No public address is available for this website.");
    }

    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var bytes = address.GetAddressBytes();
        if (bytes.Length == 4)
        {
            var (first, second, third) = (bytes[0], bytes[1], bytes[2]);
            return first is > 0 and < 224 and not (10 or 127)
                && !(first == 100 && second is >= 64 and <= 127)
                && !(first == 169 && second == 254) && !(first == 172 && second is >= 16 and <= 31)
                && !(first == 192 && (second == 168 || second == 0 && third is 0 or 2 || second == 88 && third == 99))
                && !(first == 198 && (second is 18 or 19 || second == 51 && third == 100))
                && !(first == 203 && second == 0 && third == 113);
        }
        return (bytes[0] & 0xe0) == 0x20                           // Global-unicast address space.
            && !(bytes[0] == 0x20 && (bytes[1] == 2               // 6to4 can embed private IPv4.
                || bytes[1] == 1 && (bytes[2] <= 1 || bytes[2] == 0x0d && bytes[3] == 0xb8)))
            && !(bytes[0] == 0x3f && bytes[1] == 0xff);            // Documentation space.
    }

}
