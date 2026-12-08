using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace PasswordTool_WinUI;

public sealed class VaultSiteIcon : Grid
{
    public static readonly DependencyProperty UrlProperty = DependencyProperty.Register(nameof(Url), typeof(string), typeof(VaultSiteIcon),
        new PropertyMetadata(string.Empty, (sender, _) => ((VaultSiteIcon)sender).Reload()));

    public string Url { get => (string)GetValue(UrlProperty); set => SetValue(UrlProperty, value); }

    private readonly SiteIconCache cache = App.Services.GetRequiredService<SiteIconCache>();
    private readonly Image image = new() { Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
    private readonly FontIcon fallback = new() { Glyph = "\uE774", FontSize = 14 };
    private string? host;
    private int revision;
    private bool loaded;

    public VaultSiteIcon()
    {
        Width = Height = 16;
        VerticalAlignment = VerticalAlignment.Center;
        Visibility = Visibility.Collapsed;
        fallback.VerticalAlignment = VerticalAlignment.Center;
        fallback.HorizontalAlignment = HorizontalAlignment.Center;
        IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(this, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        Children.Add(fallback);
        Children.Add(image);
        Loaded += (_, _) =>
        {
            loaded = true;
            cache.IconChanged += OnIconChanged;
            cache.EnabledChanged += OnEnabledChanged;
            Reload();
        };
        Unloaded += (_, _) =>
        {
            loaded = false;
            cache.IconChanged -= OnIconChanged;
            cache.EnabledChanged -= OnEnabledChanged;
            Reload();
        };
    }

    private void OnEnabledChanged()
    {
        if (DispatcherQueue.HasThreadAccess) Reload();
        else DispatcherQueue.TryEnqueue(Reload);
    }

    private void OnIconChanged(string changedHost) => DispatcherQueue.TryEnqueue(() =>
    {
        if (loaded && host == changedHost) Reload();
    });

    private async void Reload()
    {
        var current = ++revision;
        var showIcon = loaded && cache.Enabled;
        Visibility = showIcon ? Visibility.Visible : Visibility.Collapsed;
        host = showIcon ? SiteIconDownload.HostFor(Url) : null;
        image.Source = null;
        fallback.Visibility = Visibility.Visible;
        if (host is null) return;
        try
        {
            var bytes = await cache.TryGetAsync(host);
            if (current != revision || bytes is null) return;
            using var memory = new MemoryStream(bytes, writable: false);
            using var stream = memory.AsRandomAccessStream();
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            if (current != revision) return;
            image.Source = bitmap;
            fallback.Visibility = Visibility.Collapsed;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { /* Keep the fallback visible. */ }
    }
}
