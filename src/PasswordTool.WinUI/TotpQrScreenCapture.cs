using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using WinRT;
using ZXing;

namespace PasswordTool_WinUI;

internal static class TotpQrScreenCapture
{
    private const int HardwareDriver = 1;
    private const int WarpDriver = 5;
    private const uint BgraSupport = 0x20;
    private const uint D3D11SdkVersion = 7;
    private const int MaximumCapturePixels = 8192 * 4320;

    public static async Task<string[]?> ScanAsync(nint owner, CancellationToken cancellationToken)
    {
        if (!GraphicsCaptureSession.IsSupported()) throw new NotSupportedException();
        var picker = new GraphicsCapturePicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, owner);
        var item = await picker.PickSingleItemAsync().AsTask(cancellationToken);
        if (item is null) return null;
        cancellationToken.ThrowIfCancellationRequested();

        if ((long)item.Size.Width * item.Size.Height > MaximumCapturePixels)
            throw new InvalidOperationException("The selected capture area is too large.");
        using var bitmap = await CaptureAsync(item, cancellationToken);
        return await Task.Run(() => Decode(bitmap), cancellationToken);
    }

    private static async Task<SoftwareBitmap> CaptureAsync(GraphicsCaptureItem item, CancellationToken cancellationToken)
    {
        using var device = CreateDevice();
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device,
            DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, item.Size);
        using var session = pool.CreateCaptureSession(item);
        var frameAvailable = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pool.FrameArrived += FrameArrived;
        try
        {
            session.StartCapture();
            await frameAvailable.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
            using var frame = pool.TryGetNextFrame() ?? throw new InvalidOperationException("No screen frame was available.");
            return await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Ignore);
        }
        finally { pool.FrameArrived -= FrameArrived; }

        void FrameArrived(Direct3D11CaptureFramePool sender, object args) => frameAvailable.TrySetResult();
    }

    private static string[] Decode(SoftwareBitmap bitmap)
    {
        var width = bitmap.PixelWidth;
        var height = bitmap.PixelHeight;
        var pixels = new byte[checked(width * height * 4)];
        try
        {
            bitmap.CopyToBuffer(pixels.AsBuffer());
            var reader = new BarcodeReaderGeneric { AutoRotate = true };
            reader.Options.PossibleFormats = [BarcodeFormat.QR_CODE];
            reader.Options.TryHarder = true;
            var codes = reader.DecodeMultiple(pixels, width, height, RGBLuminanceSource.BitmapFormat.BGRA32);
            if (codes is { Length: > 0 }) return codes.Select(code => code.Text).ToArray();
            var code = reader.Decode(pixels, width, height, RGBLuminanceSource.BitmapFormat.BGRA32);
            return code is null ? [] : [code.Text];
        }
        finally { CryptographicOperations.ZeroMemory(pixels); }
    }

    private static IDirect3DDevice CreateDevice()
    {
        var result = CreateNativeDevice(HardwareDriver, out var device);
        if (result < 0) result = CreateNativeDevice(WarpDriver, out device);
        Marshal.ThrowExceptionForHR(result);

        nint dxgiDevice = 0;
        nint graphicsDevice = 0;
        try
        {
            var dxgiId = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, in dxgiId, out dxgiDevice));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out graphicsDevice));
            return MarshalInterface<IDirect3DDevice>.FromAbi(graphicsDevice);
        }
        finally
        {
            if (graphicsDevice != 0) Marshal.Release(graphicsDevice);
            if (dxgiDevice != 0) Marshal.Release(dxgiDevice);
            Marshal.Release(device);
        }
    }

    private static int CreateNativeDevice(int driver, out nint device) =>
        D3D11CreateDevice(0, driver, 0, BgraSupport, 0, 0, D3D11SdkVersion, out device, 0, 0);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags,
        nint featureLevels, uint featureLevelCount, uint sdkVersion, out nint device, nint featureLevel, nint immediateContext);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);
}
