using System.Net;
using System.Net.Http.Headers;
using PasswordTool_WinUI;

namespace PasswordTool.Presentation.Tests;

public sealed class SiteIconDownloadTests
{
    [Theory]
    [InlineData("https://Login.Example.COM/a?secret=1", "login.example.com")]
    [InlineData("http://login.example.com/b", "login.example.com")]
    [InlineData("https://example.com:8443/", null)]
    [InlineData("https://example.com@other.example.com/", null)]
    [InlineData("https://169.254.169.254/", null)]
    [InlineData("https://router.local/", null)]
    [InlineData("file://example.com/icon.ico", null)]
    public void Cache_key_uses_only_a_supported_hostname(string url, string? expected) =>
        Assert.Equal(expected, SiteIconDownload.HostFor(url));

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("100.64.1.2", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("::1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("2002:7f00:1::1", false)]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700:4700::1111", true)]
    public void Outbound_connections_require_public_addresses(string address, bool expected) =>
        Assert.Equal(expected, SiteIconDownload.IsPublic(IPAddress.Parse(address)));

    [Fact]
    public async Task Declared_icon_can_redirect_within_origin_and_saved_url_is_never_requested()
    {
        var host = SiteIconDownload.HostFor("https://example.com/login?session=hidden")!;
        var handler = new RecordingHandler(uri => uri.AbsolutePath switch
        {
            "/" => Html("""<!-- <link rel="icon" href="/comment.ico"> --><link href="/old.ico" rel="shortcut ICON">"""),
            "/old.ico" => Redirect("/new.ico"),
            "/new.ico" => Image([42]),
            _ => throw new InvalidOperationException("Unexpected icon URL.")
        });
        using var client = new HttpClient(handler);
        var result = await new SiteIconDownload(client).FetchAsync(host, Decode, default);

        Assert.Equal(new byte[] { 42 }, result);
        Assert.Equal(["https://example.com/", "https://example.com/old.ico", "https://example.com/new.ico"], handler.Requests);
    }

    [Fact]
    public async Task Cross_origin_redirect_and_oversized_image_fall_back_without_decoding()
    {
        var handler = new RecordingHandler(uri => uri.AbsolutePath switch
        {
            "/" => Html("""<link rel="icon" href="/external.ico">"""),
            "/external.ico" => Redirect("https://another.example.com/image.ico"),
            "/favicon.ico" => Image(new byte[300 * 1024]),
            _ => throw new InvalidOperationException("Unexpected icon URL.")
        });
        using var client = new HttpClient(handler);
        var result = await new SiteIconDownload(client).FetchAsync("example.com",
            (_, _) => throw new InvalidOperationException("An oversized image reached the decoder."), default);

        Assert.Null(result);
        Assert.Equal(["https://example.com/", "https://example.com/external.ico", "https://example.com/favicon.ico"], handler.Requests);
    }

    [Fact]
    public async Task Invalid_declared_icon_still_tries_the_default_path()
    {
        var handler = new RecordingHandler(uri => uri.AbsolutePath switch
        {
            "/" => Html("""<link rel="icon" href="/broken.ico">"""),
            "/broken.ico" => Image([0]),
            "/favicon.ico" => Image([42]),
            _ => throw new InvalidOperationException("Unexpected icon URL.")
        });
        using var client = new HttpClient(handler);
        var result = await new SiteIconDownload(client).FetchAsync("example.com", Decode, default);

        Assert.Equal(new byte[] { 42 }, result);
        Assert.Equal("https://example.com/favicon.ico", handler.Requests[^1]);
    }

    private static Task<byte[]?> Decode(byte[] bytes, CancellationToken _) =>
        Task.FromResult<byte[]?>(bytes is [42] ? bytes : null);

    private static HttpResponseMessage Html(string markup) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(markup, new MediaTypeHeaderValue("text/html"))
    };

    private static HttpResponseMessage Image(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private static HttpResponseMessage Redirect(string target) => new(HttpStatusCode.Redirect)
    {
        Headers = { Location = new Uri(target, UriKind.RelativeOrAbsolute) }
    };

    private sealed class RecordingHandler(Func<Uri, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Add(uri.AbsoluteUri);
            return Task.FromResult(reply(uri));
        }
    }
}
