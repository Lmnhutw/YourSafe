using PasswordTool.Autofill;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PasswordTool_WinUI;

internal sealed class SiteIconFetcher
{
    private const int IconSize = 32;
    private readonly SiteIconDownload download = new(SiteIconDownload.CreateClient());

    public Task<byte[]?> FetchAsync(string host, CancellationToken cancellationToken) =>
        download.FetchAsync(host, NormalizeIconAsync, cancellationToken);

    private static async Task<byte[]?> NormalizeIconAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        var format = bytes.AsSpan().StartsWith(new byte[] { 0, 0, 1, 0 }) ? BitmapDecoder.IcoDecoderId
            : bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ? BitmapDecoder.PngDecoderId
            : bytes.AsSpan().StartsWith(new byte[] { 255, 216, 255 }) ? BitmapDecoder.JpegDecoderId
            : bytes.AsSpan().StartsWith("GIF8"u8) ? BitmapDecoder.GifDecoderId
            : bytes.Length >= 12 && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8)
                ? BitmapDecoder.WebpDecoderId : Guid.Empty;
        if (format == Guid.Empty) return null;
        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            using var inputStream = input.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(format, inputStream).AsTask(cancellationToken).ConfigureAwait(false);
            if (decoder.PixelWidth is 0 or > 1024 || decoder.PixelHeight is 0 or > 1024) return null;
            var scale = (double)IconSize / Math.Max(decoder.PixelWidth, decoder.PixelHeight);
            var width = Math.Max(1, (int)Math.Round(decoder.PixelWidth * scale));
            var height = Math.Max(1, (int)Math.Round(decoder.PixelHeight * scale));
            var transform = new BitmapTransform { ScaledWidth = (uint)width, ScaledHeight = (uint)height };
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, transform,
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)
                .AsTask(cancellationToken).ConfigureAwait(false);
            var pixels = data.DetachPixelData();
            var square = new byte[IconSize * IconSize * 4];
            for (var row = 0; row < height; row++)
                pixels.AsSpan(row * width * 4, width * 4).CopyTo(square.AsSpan(
                    (((IconSize - height) / 2 + row) * IconSize + (IconSize - width) / 2) * 4));

            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output).AsTask(cancellationToken).ConfigureAwait(false);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, IconSize, IconSize, 96, 96, square);
            await encoder.FlushAsync().AsTask(cancellationToken).ConfigureAwait(false);
            if (output.Size > WireProtocol.MaxSiteIconBytes) return null;
            output.Seek(0);
            var png = new byte[(int)output.Size];
            using var outputStream = output.AsStreamForRead();
            await outputStream.ReadExactlyAsync(png, cancellationToken).ConfigureAwait(false);
            return WireProtocol.IsSiteIconPng(png) ? png : null;
        }
        catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
        {
            // A malformed image is a cache miss. Continue to the standard icon path when possible.
            return null;
        }
    }
}
