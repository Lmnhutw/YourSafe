using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using PasswordTool.Autofill;
using Windows.Security.Cryptography.DataProtection;

namespace PasswordTool_WinUI;

internal sealed class SiteIconCache
{
    private const int Capacity = 256;
    // Upper bound also allows base64, metadata and the Windows protection envelope.
    private const int MaxCacheFileBytes = 6 * 1024 * 1024;
    private readonly object queueSync = new();
    private readonly HashSet<string> pending = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim downloadSlots = new(2);
    private readonly SemaphoreSlim cacheLock = new(1);
    private readonly SiteIconFetcher fetcher = new();
    private readonly string cachePath;
    private CancellationTokenSource? downloads = new();
    private Dictionary<string, CacheEntry>? entries;

    private sealed record CacheEntry(byte[]? Png, DateTimeOffset RefreshAfter, DateTimeOffset RetryAfter);

    public SiteIconCache()
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PasswordTool");
#if DEBUG
        var testDirectory = Environment.GetEnvironmentVariable("PASSWORDTOOL_UI_TEST_DIRECTORY");
        if (!string.IsNullOrWhiteSpace(testDirectory)) directory = testDirectory;
#endif
        cachePath = Path.Combine(directory, "cache", "site-icons.dat");
    }

    public event Action<string>? IconChanged;
    public event Action? EnabledChanged;

    public bool Enabled { get { lock (queueSync) return downloads is not null; } }

    public void SetDownloadsEnabled(bool enabled)
    {
        CancellationTokenSource? cancel;
        lock (queueSync)
        {
            if (enabled == (downloads is not null)) return;
            cancel = downloads;
            downloads = enabled ? new() : null;
        }
        cancel?.Cancel();
        cancel?.Dispose();
        EnabledChanged?.Invoke();
    }

    public void QueueRefresh(string url)
    {
        var host = SiteIconDownload.HostFor(url);
        if (host is null) return;
        lock (queueSync)
        {
            if (downloads is null || pending.Count >= 64 || !pending.Add(host)) return;
            var token = downloads.Token;
            _ = Task.Run(() => RefreshAsync(host, token));
        }
    }

    public async Task<byte[]?> TryGetAsync(string host, CancellationToken cancellationToken = default)
    {
        await cacheLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return (await LoadAsync().ConfigureAwait(false)).GetValueOrDefault(host)?.Png; }
        finally { cacheLock.Release(); }
    }

    private async Task RefreshAsync(string host, CancellationToken cancellationToken)
    {
        try
        {
            await cacheLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var existing = (await LoadAsync().ConfigureAwait(false)).GetValueOrDefault(host);
                var now = DateTimeOffset.UtcNow;
                if (existing is not null && (existing.RefreshAfter > now || existing.RetryAfter > now)) return;
            }
            finally { cacheLock.Release(); }

            await downloadSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
            byte[]? png = null;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                try { png = await fetcher.FetchAsync(host, timeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
            }
            finally { downloadSlots.Release(); }

            await cacheLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var cache = await LoadAsync().ConfigureAwait(false);
                var previous = cache.GetValueOrDefault(host);
                var now = DateTimeOffset.UtcNow;
                if (cache.Count == Capacity && previous is null)
                    cache.Remove(cache.MinBy(pair => pair.Value.RefreshAfter > pair.Value.RetryAfter
                        ? pair.Value.RefreshAfter : pair.Value.RetryAfter).Key);
                cache[host] = png is null
                    ? new(previous?.Png, previous?.RefreshAfter ?? DateTimeOffset.MinValue, now.AddHours(6))
                    : new(png, now.AddDays(30), DateTimeOffset.MinValue);
                await PersistAsync(cache).ConfigureAwait(false);
            }
            finally { cacheLock.Release(); }
            if (png is not null && !cancellationToken.IsCancellationRequested) IconChanged?.Invoke(host);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A canceled or failed background lookup must never affect saving the credential.
        }
        finally { lock (queueSync) pending.Remove(host); }
    }

    private async Task<Dictionary<string, CacheEntry>> LoadAsync()
    {
        if (entries is not null) return entries;
        try
        {
            await using var file = File.OpenRead(cachePath);
            if (file.Length is > 0 and <= MaxCacheFileBytes)
            {
                var encrypted = new byte[(int)file.Length];
                await file.ReadExactlyAsync(encrypted).ConfigureAwait(false);
                var plain = await new DataProtectionProvider().UnprotectAsync(encrypted.AsBuffer()).AsTask().ConfigureAwait(false);
                if (plain.Length <= MaxCacheFileBytes
                    && JsonSerializer.Deserialize<Dictionary<string, CacheEntry>>(plain.ToArray()) is { Count: <= Capacity } loaded)
                {
                    return entries = loaded.Where(pair => pair.Value is not null
                            && (pair.Value.Png is null || WireProtocol.IsSiteIconPng(pair.Value.Png)))
                        .ToDictionary(StringComparer.Ordinal);
                }
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { /* A missing or unreadable cache starts empty. */ }
        return entries = new(StringComparer.Ordinal);
    }

    private async Task PersistAsync(Dictionary<string, CacheEntry> cache)
    {
        var temporary = cachePath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            var plain = JsonSerializer.SerializeToUtf8Bytes(cache);
            var encrypted = await new DataProtectionProvider("LOCAL=user").ProtectAsync(plain.AsBuffer()).AsTask().ConfigureAwait(false);
            if (encrypted.Length > MaxCacheFileBytes) return;
            await File.WriteAllBytesAsync(temporary, encrypted.ToArray()).ConfigureAwait(false);
            File.Move(temporary, cachePath, overwrite: true);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Keep the current process's cache usable when disk storage is unavailable.
            try { File.Delete(temporary); }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException) { }
        }
    }
}
