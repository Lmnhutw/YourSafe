using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using PasswordTool.Core.Services;

namespace PasswordTool_WinUI;

public sealed partial class MainPage
{
    private readonly DispatcherTimer updateCheckTimer = new() { Interval = TimeSpan.FromMinutes(15) };
    private string updatePreferencesPath = null!;
    private UpdateCheckPreferences updatePreferences = new();
    private CancellationTokenSource? updateCheckLifetime;
    private bool syncingDailyUpdateToggle;
    private bool updateCheckInProgress;
    private bool startupUpdateCheckStarted;
    private Version? offeredUpdate;

    private void InitializeUpdateChecks()
    {
        var installed = ReleaseUpdateCheck.InstalledVersion;
        InstalledVersionText.Text = $"Current version {installed}";
        AuthenticationVersionText.Text = $"YourSafe - v{installed}";
        if (installed == new Version(0, 0, 0))
        {
            InstalledVersionText.Text += " (development)";
            AuthenticationVersionText.Text += " (dev)";
            CheckUpdatesButton.IsEnabled = DailyUpdateToggle.IsEnabled = false;
            return;
        }

        updatePreferencesPath = Path.Combine(App.Services.GetRequiredService<VaultService>().StorageDirectory, "update-preferences.json");
        updateCheckTimer.Tick += async (_, _) => await CheckForUpdatesAsync(UpdateCheckTrigger.Daily);
        Loaded += async (_, _) =>
        {
            updateCheckLifetime = new();
            updatePreferences = UpdateCheckPreferences.Load(updatePreferencesPath);
            SyncDailyUpdateToggle();
            if (!startupUpdateCheckStarted)
            {
                startupUpdateCheckStarted = true;
                await CheckForUpdatesAsync(UpdateCheckTrigger.Startup);
            }
        };
        Unloaded += (_, _) =>
        {
            updateCheckTimer.Stop();
            updateCheckLifetime?.Cancel();
            updateCheckLifetime?.Dispose();
            updateCheckLifetime = null;
        };
    }

    private void SyncDailyUpdateToggle()
    {
        syncingDailyUpdateToggle = true;
        DailyUpdateToggle.IsOn = updatePreferences.DailyCheckEnabled;
        syncingDailyUpdateToggle = false;
        if (updatePreferences.DailyCheckEnabled) updateCheckTimer.Start();
        else updateCheckTimer.Stop();
    }

    private async void DailyUpdateCheck_Toggled(object sender, RoutedEventArgs e)
    {
        if (syncingDailyUpdateToggle || updateCheckLifetime is null) return;
        var preferences = updatePreferences with { DailyCheckEnabled = DailyUpdateToggle.IsOn };
        try
        {
            preferences.Save(updatePreferencesPath);
            updatePreferences = preferences;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowUpdateCheckStatus("Couldn’t save your update preference. Try again.");
            SyncDailyUpdateToggle();
            return;
        }

        SyncDailyUpdateToggle();
        await CheckForUpdatesAsync(UpdateCheckTrigger.Daily);
    }

    private async void CheckForUpdates_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(UpdateCheckTrigger.Manual);

    private async Task CheckForUpdatesAsync(UpdateCheckTrigger trigger)
    {
        if (updateCheckLifetime is null || updateCheckInProgress) return;
        var now = DateTimeOffset.UtcNow;
        if (!updatePreferences.ShouldCheck(trigger, now)) return;

        var manual = trigger == UpdateCheckTrigger.Manual;
        var cancellationToken = updateCheckLifetime.Token;
        updateCheckInProgress = true;
        CheckUpdatesButton.IsEnabled = false;
        if (manual) ShowUpdateCheckStatus("Checking for updates…");
        try
        {
            if (updatePreferences.DailyCheckEnabled)
            {
                updatePreferences = updatePreferences with { LastAttemptUtc = now };
                try { updatePreferences.Save(updatePreferencesPath); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    if (trigger == UpdateCheckTrigger.Daily) return; // Keep daily checks throttled across restarts.
                }
            }

            var (succeeded, newer) = await ReleaseUpdateCheck.CheckAsync(cancellationToken);
            if (cancellationToken.IsCancellationRequested) return;
            if (!succeeded)
            {
                if (manual) ShowUpdateCheckStatus("Couldn’t check for updates. Check your connection and try again.");
                return;
            }
            if (newer is null)
            {
                offeredUpdate = null;
                UpdateAvailableInfoBar.IsOpen = false;
                SettingsUpdateLink.Visibility = Visibility.Collapsed;
                if (manual) ShowUpdateCheckStatus("You’re using the latest available version.");
                else UpdateCheckStatus.Visibility = Visibility.Collapsed;
                return;
            }

            SettingsUpdateLink.NavigateUri = UpdateBannerLink.NavigateUri = ReleaseUpdateCheck.DownloadPage;
            SettingsUpdateLink.Visibility = Visibility.Visible;
            var message = $"YourSafe {newer} is available.";
            ShowUpdateCheckStatus(message);
            UpdateNoticeMessage.Text = $"Get YourSafe {newer} for new features and fixes. Update when you’re ready.";
            if (!UpdateAvailableInfoBar.IsOpen || offeredUpdate != newer)
            {
                UpdateAvailableInfoBar.IsOpen = true;
                AnimateUpdateNotice();
            }
            offeredUpdate = newer;
        }
        finally
        {
            updateCheckInProgress = false;
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private void AnimateUpdateNotice()
    {
        if (!uiSettings.AnimationsEnabled) return;
        var slide = new DoubleAnimation
        {
            From = 44,
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(240)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        Storyboard.SetTarget(slide, UpdateBannerTransform);
        Storyboard.SetTargetProperty(slide, nameof(TranslateTransform.X));
        var storyboard = new Storyboard();
        storyboard.Children.Add(slide);
        storyboard.Begin();
    }

    private void ShowUpdateCheckStatus(string message)
    {
        UpdateCheckStatus.Text = message;
        UpdateCheckStatus.Visibility = Visibility.Visible;
    }
}
