using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PasswordTool.Core.Services;
using PasswordTool.Presentation;

namespace PasswordTool_WinUI;

public sealed partial class MainPage
{
    private AppFlowCoordinator KeyFlow => App.Services.GetRequiredService<AppFlowCoordinator>();
    private CancellationTokenSource? keySignInRequest;
    private int keyRefresh;
    private PasskeyInfo? SelectedSignInKey => !ViewModel.IsSignedIn && KeySignInMethod.Visibility == Visibility.Visible
        ? (KeySignInMethod.SelectedItem as ComboBoxItem)?.Tag as PasskeyInfo : null;

    private void InitializePasskeys()
    {
#if DEBUG || YOURSAFE_PASSKEYS_VERIFIED
#if DEBUG
        if (Environment.GetEnvironmentVariable("YOURSAFE_TEST_PASSKEYS") != "1" ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PASSWORDTOOL_UI_TEST_DIRECTORY"))) return;
#endif
        if (WindowsPasskeyProvider.Api == 0) return;
        var allowOffline = false;
#if DEBUG || YOURSAFE_OFFLINE_KEYS_VERIFIED
        allowOffline = true;
#endif
        KeyFlow.InitializePasskeys(new WindowsPasskeyProvider(App.WindowHandle), allowOffline);
#endif
    }

    private async void RefreshPasskeys()
    {
        if (!KeyFlow.PasskeysAvailable) return;
        var refresh = ++keyRefresh;
        var login = ViewModel.FlowState == AppFlowState.Unlock && !ViewModel.IsSignedIn;
        var settings = ViewModel.IsCurrentNormalUnlock(ViewModel.LifecycleVersion);
        KeySignInMethod.Visibility = KeyProtectionSummary.Visibility = Visibility.Collapsed;
        KeySettingsCard.Visibility = BoolToVisibility(settings);
        KeySignInMethod.Items.Clear();
        KeyRows.Children.Clear();
        EmptyKeys.Visibility = Visibility.Collapsed;
        KeySettingsStatus.Text = KeyProtectionSummary.Text = string.Empty;
        MasterPasswordInput.Visibility = Visibility.Visible;
        if (!login && !settings) return;
        try
        {
            var keys = await KeyFlow.ListPasskeysAsync();
            if (refresh != keyRefresh || !IsLoaded || (settings && !ViewModel.IsCurrentNormalUnlock(ViewModel.LifecycleVersion))) return;
            if (login && keys.Length > 0)
            {
                KeySignInMethod.Items.Add(new ComboBoxItem { Content = "Master Password and Authenticator" });
                foreach (var k in keys)
                    KeySignInMethod.Items.Add(new ComboBoxItem { Content = k.Name, Tag = k });
                KeySignInMethod.Visibility = Visibility.Visible;
                var preferred = Array.FindIndex(keys, k => k.Preferred);
                KeySignInMethod.SelectedIndex = MasterPasswordInput.Password.Length == 0 ? preferred + 1 : 0;
                if (MasterPasswordInput.Visibility == Visibility.Collapsed) UnlockButton.Focus(FocusState.Programmatic);
            }
            if (!settings) return;
            RenderKeys(keys);
            KeyProtectionSummary.Visibility = BoolToVisibility(keys.Length > 0);
            KeyProtectionSummary.Text = keys.Count(k => k.Offline) == 1
                ? "Only one key supports passwordless sign-in. Keep your password and Authenticator available."
                : keys.Length == 1 ? "One key registered. Keep your password and Authenticator available."
                : $"{keys.Length} keys registered. Test your spare key in Settings.";
        }
        catch (Exception)
        {
            if (refresh == keyRefresh && settings)
                KeySettingsStatus.Text = "Unable to read local keys. Your password and Authenticator still work.";
        }
    }

    private void KeySignInMethod_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (ViewModel.IsSignedIn || ViewModel.FlowState != AppFlowState.Unlock) return;
        var key = SelectedSignInKey;
        var offline = key?.Offline == true && KeyFlow.OfflineAvailable;
        MasterPasswordInput.Visibility = InvertBoolToVisibility(offline);
        if (offline) MasterPasswordInput.Password = string.Empty;
        UnlockDescription.Text = key == null ? "Enter your Master Password, then verify your Authenticator code."
            : (offline ? "Verify your passkey." : "Enter your Master Password and verify your passkey.") +
              (key.ReplacesOtp ? "" : " An Authenticator code is also required.");
    }

    private static TextBlock KeyText(string text, bool secondary = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = secondary ? 13 : 14 };
        if (secondary) block.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        else block.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        return block;
    }

    private void RenderKeys(PasskeyInfo[] keys)
    {
        KeyRows.Children.Clear();
        EmptyKeys.Visibility = BoolToVisibility(keys.Length == 0);
        foreach (var key in keys)
        {
            var row = new Grid { Padding = new Thickness(20, 13, 16, 13), ColumnSpacing = 12,
                BorderThickness = new Thickness(0, 1, 0, 0),
                BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"] };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(7),
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"],
                Child = new FontIcon { Glyph = key.External ? "\uE8D7" : "\uE7F4", FontSize = 16 } });
            var info = new StackPanel { Spacing = 3 };
            info.Children.Add(KeyText(key.Name + (key.Preferred ? " (preferred)" : "")));
            var access = key.Offline && KeyFlow.OfflineAvailable ? "Passwordless unlock enabled" : "Master Password required";
            var policy = key.ReplacesOtp ? "Replaces Authenticator code" : "Authenticator code required";
            info.Children.Add(KeyText($"{(key.External ? "Security key" : "Windows passkey")} · {access} · {policy}", true));
            Grid.SetColumn(info, 1);
            row.Children.Add(info);
            var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
            void AddAction(string title, string action)
            {
                var item = new MenuFlyoutItem { Text = title };
                if (action == "Remove")
                    item.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
                item.Click += async (_, _) => await ManageKeyAsync(action, key);
                menu.Items.Add(item);
            }
            AddAction("Test key", "Test");
            AddAction("Rename", "Rename");
            AddAction("Sign-in permissions", "Permissions");
            menu.Items.Add(new MenuFlyoutSeparator());
            AddAction("Remove key", "Remove");
            var button = new Button { Flyout = menu, Content = new FontIcon { Glyph = "\uE712", FontSize = 16 },
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"Manage {key.Name}");
            Grid.SetColumn(button, 2);
            row.Children.Add(button);
            KeyRows.Children.Add(row);
        }
    }

    private async void AddKey_Click(object sender, RoutedEventArgs args) => await ManageKeyAsync("Register", null);

    private async Task ManageKeyAsync(string action, PasskeyInfo? selected)
    {
        var version = ViewModel.LifecycleVersion;
        if (!IsCurrentSettings(version) || settingsSecurityDialog != null || ViewModel.Settings.IsBusy) return;
        using var request = settingsSecurityDialog = new CancellationTokenSource();
        var token = request.Token;
        bool registered = false, completed = false;
        AddKeyButton.IsEnabled = false;
        KeySettingsStatus.Text = "";
        try
        {
            var lifetime = App.Services.GetRequiredService<DialogLifetime>();
            async Task<bool> Show(AppContentDialog dialog) =>
                await lifetime.ShowAsync(dialog, token, () => IsCurrentSettings(version)) == ContentDialogResult.Primary;
            var name = selected?.Name ?? "";
            bool external = false, replace = false, offline = false;
            if (action is "Register" or "Rename")
            {
                var add = action == "Register";
                var box = new TextBox { Header = add ? "2. Key name" : "Key name", Text = name, MaxLength = 48,
                    PlaceholderText = "e.g., Work laptop or YubiKey Backup" };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(box, "KeyLabel");
                var body = new StackPanel { Spacing = 10 };
                RadioButton Choice(string label, string detail) => new()
                {
                    GroupName = "PasskeyType", Padding = new Thickness(13, 11, 13, 11),
                    Style = (Style)Resources["UnlockChoice"],
                    Content = new StackPanel { Spacing = 3, Children = { KeyText(label), KeyText(detail, true) } },
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
                };
                var accent = (Microsoft.UI.Xaml.Media.SolidColorBrush)Application.Current.Resources["AccentFillColorDefaultBrush"];
                var stroke = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"];
                var contrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
                Microsoft.UI.Xaml.Media.Brush Tint(double opacity) => contrast ? accent :
                    new Microsoft.UI.Xaml.Media.SolidColorBrush(accent.Color) { Opacity = opacity };
                var outline = Tint(.32);
                var tint = contrast ? null : Tint(.045);
                Border Frame(UIElement child, bool active) => new()
                {
                    Child = child, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
                    BorderBrush = active ? outline : stroke, Background = active ? tint : null
                };
                var local = Choice("This PC (Windows Hello)", "Use your PIN, fingerprint, or face recognition. This key stays on this PC.");
                var usb = Choice("External security key (USB / NFC)", "Use a physical security key that you can carry and use on other devices.");
                CheckBox Permission(string label) => new()
                {
                    VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 0, 0, 0),
                    Content = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 13, TextWrapping = TextWrapping.Wrap }
                };
                var code = Permission("Allow this key to replace your 6-digit Authenticator code");
                var unlock = Permission("Allow passwordless unlock if supported by this key");
                unlock.IsEnabled = KeyFlow.OfflineAvailable;
                if (add)
                {
                    box.Header = KeyText("2. Key name");
                    box.CornerRadius = new CornerRadius(8);
                    box.BorderBrush = stroke;
                    box.Margin = new Thickness(0, 8, 0, 0);
                    local.IsChecked = true;
                    body.Children.Add(KeyText("1. Choose key type"));
                    body.Children.Add(local);
                    body.Children.Add(usb);
                }
                body.Children.Add(box);
                if (add)
                {
                    body.Children.Add(KeyText("Shown when choosing a key at sign-in.", true));
                    var options = new StackPanel { Children = { code, unlock }, Padding = new Thickness(14, 5, 14, 7) };
                    var note = KeyText(KeyFlow.OfflineAvailable
                        ? "Passwordless setup requires a separate verification after registration."
                        : "Passwordless unlock is unavailable on this PC or build.", true);
                    note.Visibility = BoolToVisibility(!KeyFlow.OfflineAvailable);
                    unlock.Checked += (_, _) => note.Visibility = Visibility.Visible;
                    unlock.Unchecked += (_, _) => note.Visibility = Visibility.Collapsed;
                    options.Children.Add(note);
                    const string caption = "Advanced sign-in permissions (optional)";
                    var symbol = new FontIcon { Glyph = "\uE70E", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right };
                    var heading = new Button
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Padding = new Thickness(14, 9, 14, 9), BorderThickness = new Thickness(0, 0, 0, 1),
                        BorderBrush = stroke, Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorPrimaryBrush"],
                        Content = new Grid { Children = { KeyText(caption), symbol } }
                    };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(heading, caption);
                    heading.Click += (_, _) =>
                    {
                        var expanded = options.Visibility != Visibility.Visible;
                        options.Visibility = BoolToVisibility(expanded);
                        symbol.Glyph = expanded ? "\uE70E" : "\uE70D";
                        Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(heading, expanded ? "Expanded" : "Collapsed");
                    };
                    var permissions = Frame(new StackPanel { Children = { heading, options } }, false);
                    permissions.Margin = new Thickness(0, 10, 0, 10);
                    body.Children.Add(permissions);
                    var hint = Frame(KeyText("Windows will ask you to verify your key twice to link it to this vault.", true), true);
                    hint.Padding = new Thickness(12);
                    body.Children.Add(hint);
                }
                var form = new AppContentDialog { Title = add ? "Add a passkey or security key" : "Rename key",
                    KeyRegistration = add, CenterTitle = add,
                    Content = new ScrollViewer { Content = body, MaxHeight = Math.Max(160, XamlRoot.Size.Height - 240) },
                    PrimaryButtonText = "Continue", CloseButtonText = "Cancel", IsPrimaryButtonEnabled = false };
                if (add)
                {
                    form.Resources["ContentDialogMaxWidth"] = 456d;
                    form.Resources["ContentDialogPadding"] = new Thickness(24, 14, 24, 22);
                    form.DefaultButton = ContentDialogButton.Primary;
                    var close = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 },
                        Style = (Style)Application.Current.Resources["SubtleButtonStyle"], HorizontalAlignment = HorizontalAlignment.Right };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, "Close");
                    close.Click += (_, _) => form.Hide();
                    var title = KeyText("Add a passkey or security key");
                    title.FontSize = 17;
                    title.VerticalAlignment = VerticalAlignment.Center;
                    title.Margin = new Thickness(0, 0, 36, 0);
                    form.Title = new Grid { Children = { title, close }, BorderBrush = stroke,
                        BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(24, 0, 18, 12),
                        Margin = new Thickness(-24, 0, -24, 12) };
                }
                box.TextChanged += (_, _) => form.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(box.Text) && box.Text.Trim() != selected?.Name;
                if (!await Show(form)) return;
                name = box.Text.Trim();
                external = usb.IsChecked == true;
                replace = code.IsChecked == true;
                offline = unlock.IsChecked == true;
            }
            if (action == "Remove" && selected != null && !await Show(new AppContentDialog
            {
                Title = "Remove key?", PrimaryButtonText = "Remove key", CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                Content = KeyText($"Remove “{name}” from this vault on this PC? The key will stay on the authenticator. Keep your Master Password and Authenticator available.", true)
            })) return;
            if (action == "Permissions" && selected != null)
            {
                var changes = new StackPanel { Spacing = 8 };
                changes.Children.Add(KeyText(name));
                changes.Children.Add(KeyText("Choose one change to verify with your Master Password and a fresh Authenticator code.", true));
                var permissions = new AppContentDialog { Title = "Sign-in permissions", Content = changes,
                    PrimaryButtonText = "Continue", CloseButtonText = "Cancel", IsPrimaryButtonEnabled = false };
                void Option(string label, string command, bool enabled = true)
                {
                    var option = new RadioButton { Content = KeyText(label, true), IsEnabled = enabled };
                    option.Checked += (_, _) => { action = command; permissions.IsPrimaryButtonEnabled = true; };
                    changes.Children.Add(option);
                }
                if (selected.ReplacesOtp) Option("Require Authenticator code", "RequireOtp");
                else Option("Replace sign-in code with this key", "ReplaceOtp");
                if (selected.Offline) Option("Require Master Password", "DisableOffline");
                else Option("Set up passwordless sign-in", "EnableOffline", KeyFlow.OfflineAvailable);
                if (selected.Preferred) Option("Prefer Master Password", "UsePassword");
                else Option("Prefer this key at sign-in", "Prefer");
                if (!await Show(permissions)) return;
            }
            if (!IsCurrentSettings(version) || token.IsCancellationRequested) return;
            if (action == "Test" && selected != null)
            {
                if (selected.Offline && !KeyFlow.OfflineAvailable)
                {
                    KeySettingsStatus.Text = "This PC cannot verify the passwordless key. Use a compatible Windows build.";
                    return;
                }
                await KeyFlow.TestPasskeyAsync(selected.Id, token);
                if (IsCurrentSettings(version))
                    KeySettingsStatus.Text = selected.Offline
                        ? "Key verified against this vault. Restart behavior requires a separate check."
                        : "Key verified. Your sign-in settings are unchanged.";
                return;
            }
            var explanation = action switch
            {
                "Remove" => "This removes the key from this vault on this PC. The credential on the authenticator is not deleted.",
                "EnableOffline" => "Verify this key twice. Anyone who can use it and meet the sign-in requirements can open this vault without your Master Password.",
                "ReplaceOtp" => "Use this verified key instead of an Authenticator code for sign-in only.",
                _ => "Verify your Master Password and enter a fresh Authenticator code to change sign-in settings."
            };
            var password = await dialogs.PromptMasterPasswordAsync(action == "Register" ? "Register key" : $"Verify changes to {name}", "Continue", token, explanation);
            if (password == null || !IsCurrentSettings(version)) return;
            var otp = await dialogs.PromptTotpAsync("Verify Authenticator", "Enter a new 6-digit code.", token);
            if (otp == null || !IsCurrentSettings(version)) return;
            if (action == "Register")
            {
                var id = await KeyFlow.AddPasskeyAsync(name, external, replace, password, otp, token);
                registered = true;
                if (!IsCurrentSettings(version)) return;
                if (offline)
                {
                    password = await dialogs.PromptMasterPasswordAsync("Enable passwordless unlock", "Continue", token,
                        "Key registered. Verify twice more to unlock without your Master Password. Cancel to keep requiring it.");
                    if (password == null || !IsCurrentSettings(version)) return;
                    otp = await dialogs.PromptTotpAsync("Verify Authenticator", "Wait for a new 6-digit code.", token);
                    if (otp == null || !IsCurrentSettings(version)) return;
                    await KeyFlow.ChangePasskeyAsync(id, PasskeyChange.EnableOffline, "", password, otp, token);
                }
            }
            else if (selected != null)
                await KeyFlow.ChangePasskeyAsync(selected.Id, Enum.Parse<PasskeyChange>(action), name, password, otp, token);
            completed = true;
            if (IsCurrentSettings(version)) RefreshPasskeys();
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentSettings(version)) KeySettingsStatus.Text = registered ? "Key registered. Master Password still required." : "Request canceled.";
        }
        catch (Exception)
        {
            if (IsCurrentSettings(version))
                KeySettingsStatus.Text = registered ? "Key registered. Passwordless setup failed. Master Password still required." : action == "Test"
                    ? "Could not verify this key. Check the selected key and try again."
                    : "No change saved. Check your password, use a fresh code and verify that your key supports this action.";
        }
        finally
        {
            if (registered && !completed && IsCurrentSettings(version))
            {
                RefreshPasskeys();
                KeySettingsStatus.Text = "Key registered. Passwordless unlock was not enabled. Master Password still required.";
            }
            settingsSecurityDialog = null;
            AddKeyButton.IsEnabled = true;
            UpdateHelloControls();
        }
    }

    private async Task SignInWithKeyAsync(PasskeyInfo key)
    {
        using var request = keySignInRequest = new CancellationTokenSource();
        var token = request.Token;
        KeySignInMethod.IsEnabled = false;
        var offline = key.Offline && KeyFlow.OfflineAvailable;
        try
        {
            var password = offline ? string.Empty : MasterPasswordInput.Password;
            if (!offline && !await ViewModel.ValidateMasterPasswordAsync(password))
            {
                RefreshAuthenticationValidation();
                return;
            }
            var otp = key.ReplacesOtp ? "" : await dialogs.PromptTotpAsync("Verify Authenticator", "Enter the 6-digit sign-in code.", token);
            if (otp == null) return;
            MasterPasswordInput.Password = "";
            if (await ViewModel.SignInWithPasskeyAsync(key.Id, password, otp, offline, token))
            {
                hadSignIn = true;
                ApplyShellState();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!token.IsCancellationRequested && ViewModel.FlowState == AppFlowState.Unlock)
                await dialogs.ShowErrorAsync("Sign-in failed", "Check your key and sign-in details, or choose Master Password and Authenticator.", token);
        }
        finally
        {
            keySignInRequest = null;
            KeySignInMethod.IsEnabled = true;
        }
    }
}
