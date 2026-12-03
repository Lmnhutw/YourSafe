using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PasswordTool.Core.Models;
using PasswordTool.Presentation;
using Windows.Foundation;

namespace PasswordTool_WinUI;

/// <summary>A live, secret-free view shared by the vault flyout and Details.</summary>
public sealed partial class TotpPanel : UserControl, IDisposable
{
    private readonly AppFlowCoordinator flow = App.Services.GetRequiredService<AppFlowCoordinator>();
    private readonly ShellViewModel shell = App.Services.GetRequiredService<ShellViewModel>();
    private readonly Guid credentialId;
    private readonly long version;
    private readonly bool compact;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer timer = new();
    private readonly EllipseGeometry fullCountdown = new() { Center = new Point(12, 12), RadiusX = 12, RadiusY = 12 };
    private readonly PathGeometry countdownSector = new();
    private readonly LineSegment countdownEdge = new();
    private readonly ArcSegment countdownArc = new() { Point = new Point(12, 0), Size = new Size(12, 12), SweepDirection = SweepDirection.Clockwise };
    private TotpCodeResult? current;
    private bool busy;
    private bool copying;
    private bool stopped;
    private int announcedSeconds = -1;
    private long copyFeedbackUntil;

    private Button ActiveCopyButton => compact ? copy : detailsCopy;

    internal TotpPanel(Guid credentialId, bool compact = false)
    {
        InitializeComponent();
        this.credentialId = credentialId;
        this.compact = compact;
        version = shell.LifecycleVersion;
        timer.Interval = compact && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled
            ? TimeSpan.FromMilliseconds(33) : TimeSpan.FromSeconds(1);
        var sector = new PathFigure { StartPoint = new Point(12, 12), IsClosed = true, IsFilled = true };
        sector.Segments.Add(countdownEdge);
        sector.Segments.Add(countdownArc);
        countdownSector.Figures.Add(sector);
        if (compact)
        {
            card.Style = (Style)Resources["CompactTotpCardStyle"];
            body.Style = (Style)Resources["CompactTotpPanelStyle"];
            firstHalf.Style = secondHalf.Style = (Style)Resources["CompactTotpCodeTextStyle"];
            detailsHeader.Visibility = detailsActions.Visibility = Visibility.Collapsed;
            timeIndicator.Visibility = compactActions.Visibility = Visibility.Visible;
        }
        ResetCopyFeedback();
        timer.Tick += Tick;
        Loaded += async (_, _) =>
        {
            if (stopped || timer.IsEnabled) return;
            shell.PropertyChanged -= Shell_PropertyChanged;
            shell.PropertyChanged += Shell_PropertyChanged;
            await RefreshAsync();
            if (!stopped) timer.Start();
        };
    }

    private bool IsCurrent => !stopped && shell.IsCurrentNormalUnlock(version);

    private void Shell_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!IsCurrent) Dispose();
    }

    private async void Tick(object? sender, object e)
    {
        if (!IsCurrent) { Dispose(); return; }
        if (copyFeedbackUntil != 0 && Environment.TickCount64 >= copyFeedbackUntil) ResetCopyFeedback();
        if (current is null) return;
        var now = DateTimeOffset.UtcNow;
        if (now >= current.ExpiresAtUtc || now < current.ExpiresAtUtc.AddSeconds(-current.PeriodSeconds))
        {
            ClearCode();
            await RefreshAsync();
        }
        else UpdateCountdown(now);
    }

    private async Task RefreshAsync()
    {
        if (busy || !IsCurrent) return;
        busy = true;
        try
        {
            var value = await flow.GetWebsiteTotpCodeAsync(credentialId, lifetime.Token);
            if (!IsCurrent) return;
            var now = DateTimeOffset.UtcNow;
            if (now >= value.ExpiresAtUtc || now < value.ExpiresAtUtc.AddSeconds(-value.PeriodSeconds))
                throw new OperationCanceledException();
            current = value;
            ResetCopyFeedback();
            var half = value.Code.Length / 2;
            firstHalf.Text = value.Code[..half];
            secondHalf.Text = value.Code[half..];
            AutomationProperties.SetName(code, firstHalf.Text + "\u2009" + secondHalf.Text);
            ActiveCopyButton.IsEnabled = !copying;
            UpdateCountdown(now);
        }
        catch (Exception)
        {
            if (!stopped) Stop("Authenticator code unavailable. Unlock the vault and reopen this panel.");
        }
        finally { busy = false; }
    }

    private void UpdateCountdown(DateTimeOffset now)
    {
        if (current is null) return;
        var seconds = Math.Clamp((current.ExpiresAtUtc - now).TotalSeconds, 0, current.PeriodSeconds);
        if (compact)
        {
            var remaining = seconds / current.PeriodSeconds;
            if (remaining >= 0.999) progress.Data = fullCountdown;
            else if (remaining <= 0) progress.Data = null;
            else
            {
                var angle = (1 - remaining) * 2 * Math.PI;
                countdownEdge.Point = new Point(12 + 12 * Math.Sin(angle), 12 - 12 * Math.Cos(angle));
                countdownArc.IsLargeArc = remaining > 0.5;
                if (progress.Data != countdownSector) progress.Data = countdownSector;
            }
        }
        var rounded = (int)Math.Ceiling(seconds);
        if (announcedSeconds == rounded) return;
        announcedSeconds = rounded;
        if (compact) AutomationProperties.SetHelpText(timeIndicator, $"Code expires in {rounded} seconds.");
        else secondsBadge.Text = $"{rounded}s";
    }

    private async void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (!IsCurrent || copying || !ActiveCopyButton.IsEnabled) return;
        copying = true;
        ActiveCopyButton.IsEnabled = false;
        try
        {
            await flow.CopyWebsiteTotpAsync(credentialId, lifetime.Token);
            if (IsCurrent)
            {
                if (compact) copyIcon.Symbol = Symbol.Accept;
                else detailsCopy.Content = "Copied";
                ToolTipService.SetToolTip(ActiveCopyButton, "Copied");
                AutomationProperties.SetHelpText(ActiveCopyButton, "Copied.");
                copyFeedbackUntil = Environment.TickCount64 + 1500;
            }
        }
        catch (Exception) { if (!stopped) Stop("Copy failed. Unlock the vault and reopen this panel."); }
        finally
        {
            copying = false;
            if (IsCurrent && current is not null) ActiveCopyButton.IsEnabled = true;
        }
    }

    private void ResetCopyFeedback()
    {
        copyFeedbackUntil = 0;
        if (compact) copyIcon.Symbol = Symbol.Copy;
        else detailsCopy.Content = "Copy code";
        ToolTipService.SetToolTip(ActiveCopyButton, "Copy authenticator code");
        AutomationProperties.SetHelpText(ActiveCopyButton, string.Empty);
    }

    private void ClearCode()
    {
        current = null;
        firstHalf.Text = secondHalf.Text = string.Empty;
        AutomationProperties.SetName(code, string.Empty);
        progress.Data = null;
        announcedSeconds = -1;
        AutomationProperties.SetHelpText(timeIndicator, string.Empty);
        secondsBadge.Text = "—";
        ActiveCopyButton.IsEnabled = false;
    }

    private void Stop(string message)
    {
        Dispose();
        status.Text = message;
        status.Visibility = Visibility.Visible;
    }

    public void Dispose()
    {
        if (stopped) return;
        stopped = true;
        timer.Stop();
        timer.Tick -= Tick;
        shell.PropertyChanged -= Shell_PropertyChanged;
        lifetime.Cancel();
        lifetime.Dispose();
        ClearCode();
        status.Text = string.Empty;
    }
}
