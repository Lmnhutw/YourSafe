using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using PasswordTool.Core.Inspection;
using PasswordTool.Core.Models;
using PasswordTool.Presentation;

namespace PasswordTool_WinUI;

public sealed partial class MainPage
{
    private string? inspectedToolHash;

    private void HashToolColumns_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (sender is not Grid grid || grid.Children.Count != 2 || grid.Children[1] is not FrameworkElement results
            || args.NewSize.Width <= 0) return;

        var wide = args.NewSize.Width >= 840;
        if ((Grid.GetColumn(results) == 1) == wide) return;

        grid.ColumnDefinitions[0].Width = new GridLength(wide ? 3 : 1, GridUnitType.Star);
        grid.ColumnDefinitions[1].Width = wide ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        grid.ColumnSpacing = wide ? 18 : 0;
        grid.RowSpacing = wide ? 0 : 16;
        Grid.SetColumn(results, wide ? 1 : 0);
        Grid.SetRow(results, wide ? 0 : 1);
    }

    private void HashModeSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (HashInspectPanel is null || HashErrorInfoBar is null) return;

        var mode = sender.Items.IndexOf(sender.SelectedItem);
        HashGeneratePanel.Visibility = BoolToVisibility(mode == 0);
        HashVerifyPanel.Visibility = BoolToVisibility(mode == 1);
        HashInspectPanel.Visibility = BoolToVisibility(mode == 2);
        ResetToolGenerator();
        HashGeneratePassword.Password = string.Empty;
        HashVerifyPassword.Password = string.Empty;
        ResetHashVerification();
        HashErrorInfoBar.IsOpen = false;
    }

    private void HashGenerationMode_Changed(object sender, RoutedEventArgs e)
    {
        if (HashGenerationFields is null || HashGeneratedCard is null || HashErrorInfoBar is null) return;

        var showHash = BoolToVisibility(HashGenerationToggle.IsChecked == true);
        HashGenerationFields.Visibility = showHash;
        HashGeneratedCard.Visibility = showHash;
        HashGeneratePassword.Password = string.Empty;
        ClearGeneratedHash();
        HashErrorInfoBar.IsOpen = false;
    }

    private void HashAlgorithmShortcuts_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (HashAlgorithmPicker is null || sender.SelectedItem?.Tag is not string key) return;

        var algorithm = ViewModel.HashTool.Algorithms.FirstOrDefault(option => option.AlgorithmName == key);
        if (algorithm is not null) HashAlgorithmPicker.SelectedItem = algorithm;
    }

    private void HashAlgorithmPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HashAlgorithmShortcuts is null || HashErrorInfoBar is null) return;

        var key = (HashAlgorithmPicker.SelectedItem as HashAlgorithmOption)?.AlgorithmName;
        var correspondingItem = HashAlgorithmShortcuts.Items.FirstOrDefault(item => item.Tag is string tag && tag == key);
        if (HashAlgorithmShortcuts.SelectedItem != correspondingItem)
            HashAlgorithmShortcuts.SelectedItem = correspondingItem;

        ClearGeneratedHash();
        HashErrorInfoBar.IsOpen = false;
    }

    private void ResetToolGenerator()
    {
        if (ToolGeneratorStatus is null || HashGeneratedCard is null) return;

        toolGenerationVersion++;
        ToolGeneratedPassword.Text = string.Empty;
        ToolGeneratedStrength.Text = string.Empty;
        ToolGeneratedLength.Text = string.Empty;
        ToolStrengthMeter.Visibility = Visibility.Collapsed;
        ToolCopyGeneratedPassword.IsEnabled = false;
        ToolGeneratorStatus.IsOpen = false;
        ToolGeneratorStatus.Message = string.Empty;
        ClearGeneratedHash();
    }

    private void ClearGeneratedHash()
    {
        ViewModel.HashTool.GeneratedHash = string.Empty;
        HashCopyGenerated.IsEnabled = false;
        HashInspectGenerated.IsEnabled = false;
        HashGeneratedDetails.Text = string.Empty;
    }

    private void ToolPasswordType_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs e)
    {
        if (ToolWordPairs is null || ToolCharacterOptions is null) return;

        var passphrase = sender.SelectedItem == ToolUsePassphrase;
        ToolPasswordLengthSettings.Visibility = ToolCharacterOptions.Visibility = InvertBoolToVisibility(passphrase);
        ToolWordPairs.Visibility = BoolToVisibility(passphrase);
        ResetToolGenerator();
    }

    private void ToolGeneratorOptions_Changed(object sender, RoutedEventArgs e) => ResetToolGenerator();

    private void ToolGeneratorNumber_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args) => ResetToolGenerator();

    private void ToolPasswordLength_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (ToolPasswordLengthSlider?.IsLoaded == true && args.NewValue == Math.Truncate(args.NewValue)
            && double.IsFinite(args.NewValue) && ToolPasswordLengthSlider.Value != args.NewValue)
            ToolPasswordLengthSlider.Value = args.NewValue;

        ResetToolGenerator();
    }

    private void ToolPasswordLengthSlider_Changed(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (ToolPasswordLengthSlider?.IsLoaded == true && ToolPasswordLength.Value != args.NewValue)
            ToolPasswordLength.Value = args.NewValue;
    }

    private void ToolLengthPreset_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string preset } && int.TryParse(preset, out var length))
            ToolPasswordLength.Value = length;
    }

    private void ToolGeneratePasswordButton_Click(object sender, RoutedEventArgs e)
    {
        var version = ViewModel.LifecycleVersion;
        if (!ViewModel.IsCurrentUnlock(version) || ViewModel.CurrentRoute != AppRoute.HashTool
            || HashModeSelector.SelectedItem != HashModeSelector.Items[0]) return;

        ResetToolGenerator();
        HashErrorInfoBar.IsOpen = false;

        try
        {
            var passphrase = ToolPasswordType.SelectedItem == ToolUsePassphrase;
            var count = passphrase ? ToolWordPairs.Value : ToolPasswordLength.Value;
            if (!double.IsFinite(count) || count != Math.Truncate(count))
                throw new ArgumentException(passphrase ? "Enter a whole number of word pairs." : "Enter a whole number of characters.");

            var generated = passphrase ? passwordGenerator.GeneratePassphrase((int)count)
                : passwordGenerator.GeneratePassword(new PasswordGenerationOptions
                {
                    Length = (int)count,
                    IncludeUppercase = ToolUppercase.IsChecked == true,
                    IncludeLowercase = ToolLowercase.IsChecked == true,
                    IncludeDigits = ToolDigits.IsChecked == true,
                    IncludeSymbols = ToolSymbols.IsChecked == true,
                    ExcludeAmbiguousCharacters = ToolExcludeAmbiguous.IsChecked == true
                });
            var strength = passphrase ? passwordGenerator.EstimatePassphraseStrength((int)count)
                : passwordGenerator.EstimatePasswordStrength(generated);

            toolGeneratedLifecycleVersion = version;
            ToolGeneratedPassword.Text = generated;
            ToolGeneratedStrength.Text = $"{strength.Rating} · approximately {strength.EstimatedEntropyBits:0} bits";
            ToolGeneratedLength.Text = passphrase ? $"{count:0} word pairs" : $"{generated.Length} characters";
            ToolStrengthMeter.Value = Math.Min(ToolStrengthMeter.Maximum, strength.EstimatedEntropyBits);
            ToolStrengthMeter.Visibility = Visibility.Visible;
            ToolCopyGeneratedPassword.IsEnabled = true;

            if (HashGenerationToggle.IsChecked == true) GenerateToolHash(generated);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (ViewModel.IsCurrentUnlock(version) && ViewModel.CurrentRoute == AppRoute.HashTool)
                    ToolGeneratedStrength.StartBringIntoView();
            });
        }
        catch (ArgumentException error)
        {
            ShowToolGeneratorStatus("Could not generate password", error.Message, InfoBarSeverity.Error);
        }
    }

    private void ShowToolGeneratorStatus(string title, string message, InfoBarSeverity severity)
    {
        ToolGeneratorStatus.Title = title;
        ToolGeneratorStatus.Message = message;
        ToolGeneratorStatus.Severity = severity;
        ToolGeneratorStatus.IsOpen = true;
        ToolGeneratorStatus.StartBringIntoView();
    }

    private async void CopyToolGeneratedPassword_Click(object sender, RoutedEventArgs e)
    {
        if (!ToolCopyGeneratedPassword.IsEnabled || string.IsNullOrEmpty(ToolGeneratedPassword.Text)) return;
        var generation = toolGenerationVersion;
        var version = toolGeneratedLifecycleVersion;
        var value = ToolGeneratedPassword.Text;
        bool CanCopy() => generation == toolGenerationVersion && ViewModel.IsCurrentUnlock(version)
            && ViewModel.CurrentRoute == AppRoute.HashTool
            && HashModeSelector.SelectedItem == HashModeSelector.Items[0];
        if (!CanCopy()) return;
        ToolCopyGeneratedPassword.IsEnabled = false;
        try
        {
            await sensitiveClipboard.CopyAsync(value, CanCopy);
            if (!CanCopy()) return;
            ToolGeneratorStatus.Title = "Copied";
            ToolGeneratorStatus.Message = "Generated password copied. YourSafe will try to clear it after 30 seconds.";
            ToolGeneratorStatus.Severity = InfoBarSeverity.Success;
            ToolGeneratorStatus.IsOpen = true;
            DispatcherQueue.TryEnqueue(() => { if (CanCopy()) ToolGeneratorStatus.StartBringIntoView(); });
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!CanCopy()) return;
            ToolGeneratorStatus.Title = "Copy failed";
            ToolGeneratorStatus.Message = "The clipboard is unavailable. Try copying again.";
            ToolGeneratorStatus.Severity = InfoBarSeverity.Error;
            ToolGeneratorStatus.IsOpen = true;
            DispatcherQueue.TryEnqueue(() => { if (CanCopy()) ToolGeneratorStatus.StartBringIntoView(); });
        }
        finally
        {
            value = string.Empty;
            if (CanCopy()) ToolCopyGeneratedPassword.IsEnabled = true;
        }
    }

    private void GenerateHashButton_Click(object sender, RoutedEventArgs e)
    {
        var typedPassword = HashGeneratePassword.Password;
        HashGeneratePassword.Password = string.Empty;
        GenerateToolHash(string.IsNullOrEmpty(typedPassword) ? ToolGeneratedPassword.Text : typedPassword);
    }

    private void GenerateToolHash(string password)
    {
        ClearGeneratedHash();
        ViewModel.HashTool.GenerateCommand.Execute(password);
        HashErrorInfoBar.IsOpen = !string.IsNullOrWhiteSpace(ViewModel.HashTool.ErrorMessage);

        var hasHash = !string.IsNullOrEmpty(ViewModel.HashTool.GeneratedHash);
        HashCopyGenerated.IsEnabled = HashInspectGenerated.IsEnabled = hasHash;
        var info = ViewModel.HashTool.Inspection;
        if (hasHash && info is not null)
            HashGeneratedDetails.Text = $"{FormatHashAlgorithm(info)} · {FormatHashCosts(info)} · {FormatSaltEncoding(info)}";
    }

    private async void HashCopyGenerated_Click(object sender, RoutedEventArgs e)
    {
        var value = ViewModel.HashTool.GeneratedHash;
        var version = ViewModel.LifecycleVersion;
        bool CanCopy() => value.Length > 0 && ViewModel.IsCurrentUnlock(version) && ViewModel.CurrentRoute == AppRoute.HashTool
            && HashGenerationToggle.IsChecked == true && HashModeSelector.SelectedItem == HashModeSelector.Items[0]
            && ViewModel.HashTool.GeneratedHash == value;

        if (!CanCopy()) return;
        HashCopyGenerated.IsEnabled = false;
        try
        {
            await sensitiveClipboard.CopyAsync(value, CanCopy);
            if (CanCopy()) ShowToolGeneratorStatus("Copied", "Generated hash copied.", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (CanCopy()) ShowToolGeneratorStatus("Copy failed", "The clipboard is unavailable. Try copying again.", InfoBarSeverity.Error);
        }
        finally
        {
            if (CanCopy()) HashCopyGenerated.IsEnabled = true;
        }
    }

    private void HashInspectGenerated_Click(object sender, RoutedEventArgs e)
    {
        var hash = ViewModel.HashTool.GeneratedHash;
        if (string.IsNullOrEmpty(hash)) return;

        HashModeSelector.SelectedItem = HashModeSelector.Items[2];
        HashInspectStored.Text = hash;
        InspectToolHash();
    }

    private void ResetHashVerification()
    {
        ViewModel.HashTool.ResetVerification();
        if (HashVerifyFacts is null || HashVerifyResultBar is null) return;

        HashVerifyEmpty.Visibility = Visibility.Visible;
        HashVerifyResultBar.IsOpen = false;
        HashVerifyFacts.ItemsSource = null;
    }

    private void HashVerifyPassword_PasswordChanged(object sender, RoutedEventArgs e)
    {
        // The automatic clear after submit may raise a deferred PasswordChanged event.
        if (HashVerifyPassword.Password.Length > 0) ResetHashVerification();
    }

    private void HashVerifyStored_TextChanged(object sender, TextChangedEventArgs e) => ResetHashVerification();

    private void VerifyHashButton_Click(object sender, RoutedEventArgs e)
    {
        var request = new HashVerificationRequest(HashVerifyPassword.Password, HashVerifyStored.Text);
        HashVerifyPassword.Password = string.Empty;
        ResetHashVerification();

        var started = Stopwatch.GetTimestamp();
        ViewModel.HashTool.VerifyCommand.Execute(request);
        var elapsed = Stopwatch.GetElapsedTime(started);
        var hasError = !string.IsNullOrWhiteSpace(ViewModel.HashTool.ErrorMessage);
        HashErrorInfoBar.IsOpen = hasError;

        if (string.IsNullOrEmpty(ViewModel.HashTool.VerificationResult)) return;

        HashVerifyEmpty.Visibility = Visibility.Collapsed;
        HashVerifyResultBar.IsOpen = true;
        HashVerifyResultBar.Severity = ViewModel.HashTool.VerificationMatched == true ? InfoBarSeverity.Success
            : hasError ? InfoBarSeverity.Error : InfoBarSeverity.Warning;

        var info = App.Services.GetRequiredService<PasswordHashInspector>().Inspect(request.StoredHash);
        HashVerifyFacts.ItemsSource = new[]
        {
            new HashToolFact("Detected algorithm", string.IsNullOrEmpty(info.Hash) ? "Unknown format" : FormatHashAlgorithm(info)),
            new HashToolFact("Execution time", $"{elapsed.TotalMilliseconds:N1} ms")
        };
    }

    private void HashInspectStored_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (HashInspectionResults is not null && HashInspectStored.Text != inspectedToolHash)
            HashInspectionResults.Visibility = Visibility.Collapsed;
    }

    private void InspectHashButton_Click(object sender, RoutedEventArgs e) => InspectToolHash();

    private void InspectToolHash()
    {
        inspectedToolHash = HashInspectStored.Text;
        ViewModel.HashTool.InspectCommand.Execute(inspectedToolHash);
        var hasError = !string.IsNullOrWhiteSpace(ViewModel.HashTool.ErrorMessage);
        HashErrorInfoBar.IsOpen = hasError;

        var info = ViewModel.HashTool.Inspection;
        if (hasError || info is null)
        {
            HashInspectionResults.Visibility = Visibility.Collapsed;
            return;
        }

        var valid = !string.IsNullOrEmpty(info.Hash);
        var verdict = valid ? (info.IsSecureForPasswordStorage ? "Recommended" : "Review parameters") : "Unsupported or invalid";
        HashInspectionFacts.ItemsSource = new[]
        {
            new HashToolFact("Algorithm", FormatHashAlgorithm(info)),
            new HashToolFact("Secure for password storage", verdict, info.IsSecureForPasswordStorage),
            new HashToolFact("Cost / memory", FormatHashCosts(info)),
            new HashToolFact("Salt encoding", valid ? FormatSaltEncoding(info) : "Unavailable")
        };
        HashInspectionComponents.ItemsSource = valid ? new[]
        {
            new HashToolFact("Identifier", info.AlgorithmName),
            new HashToolFact("Version", info.Version?.ToString() ?? "Not encoded"),
            new HashToolFact("Parameters", FormatHashCosts(info)),
            new HashToolFact("Salt", info.Salt ?? "None"),
            new HashToolFact("Digest", info.Hash!)
        } : null;
        HashInspectionDetailsTitle.Text = valid ? "Hash components" : "Format details";
        HashInspectionText.Text = info.Notes;
        HashInspectionResults.Visibility = Visibility.Visible;
    }

    private static string FormatHashAlgorithm(PasswordHashInfo info) =>
        info.Version is int version ? $"{info.AlgorithmName} (v{version})" : info.AlgorithmName;

    private static string FormatHashCosts(PasswordHashInfo info)
    {
        var costs = new List<string>();
        var isScrypt = string.Equals(info.AlgorithmName, "scrypt", StringComparison.OrdinalIgnoreCase);
        if (info.WorkFactor is int factor) costs.Add(isScrypt ? $"N = {factor:N0}" : $"Cost {factor:N0}");
        if (info.MemoryCost is int memory) costs.Add(isScrypt ? $"r = {memory}" : $"{memory:N0} KiB");
        if (info.Iterations is int iterations) costs.Add($"{iterations:N0} iterations");
        if (info.Parallelism is int parallelism) costs.Add($"p = {parallelism}");
        return costs.Count == 0 ? "Not encoded" : string.Join(" · ", costs);
    }

    private static string FormatSaltEncoding(PasswordHashInfo info)
    {
        if (string.IsNullOrEmpty(info.Salt)) return "No salt";
        if (info.AlgorithmName.StartsWith("bcrypt", StringComparison.OrdinalIgnoreCase)) return "bcrypt Base64";
        var padding = info.Salt.Length - info.Salt.TrimEnd('=').Length;
        return $"Base64 ({info.Salt.Length / 4 * 3 - padding} bytes)";
    }
}

public sealed record HashToolFact(string Label, string Value, bool IsSuccess = false);
