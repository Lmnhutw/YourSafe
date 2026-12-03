using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PasswordTool.Core.Models;
using PasswordTool.Core.Services;

namespace PasswordTool_WinUI;

internal sealed class PasswordGeneratorDialogService(PasswordGeneratorService generator, DialogLifetime lifetime)
{
    private readonly SemaphoreSlim dialogGate = new(1, 1);

    public async Task<string?> ShowAsync(CancellationToken cancellationToken = default, bool startInPassphraseMode = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await dialogGate.WaitAsync(cancellationToken);
        string generated = string.Empty;
        try
        {
            var content = new PasswordGeneratorContent();
            content.ModeInput.SelectedIndex = startInPassphraseMode ? 1 : 0;

            void Generate()
            {
                try
                {
                    var passphrase = content.ModeInput.SelectedIndex == 1;
                    generated = passphrase
                        ? generator.GeneratePassphrase((int)content.ChunksInput.Value)
                        : generator.GeneratePassword(new PasswordGenerationOptions
                        {
                            Length = (int)content.LengthInput.Value,
                            IncludeUppercase = content.Uppercase.IsChecked == true,
                            IncludeLowercase = content.Lowercase.IsChecked == true,
                            IncludeDigits = content.Digits.IsChecked == true,
                            IncludeSymbols = content.Symbols.IsChecked == true
                        });
                    var strength = passphrase
                        ? generator.EstimatePassphraseStrength((int)content.ChunksInput.Value)
                        : generator.EstimatePasswordStrength(generated);
                    content.GeneratedText.Text = generated;
                    content.StrengthText.Text = $"{strength.Rating} · approximately {strength.EstimatedEntropyBits:0} bits";
                    content.ErrorText.Text = string.Empty;
                }
                catch (ArgumentException exception)
                {
                    generated = string.Empty;
                    content.GeneratedText.Text = string.Empty;
                    content.StrengthText.Text = string.Empty;
                    content.ErrorText.Text = exception.Message;
                }
            }

            void UpdateMode()
            {
                var passphrase = content.ModeInput.SelectedIndex == 1;
                content.LengthInput.Visibility = passphrase ? Visibility.Collapsed : Visibility.Visible;
                content.CharacterOptions.Visibility = content.LengthInput.Visibility;
                content.ChunksInput.Visibility = passphrase ? Visibility.Visible : Visibility.Collapsed;
                Generate();
            }
            content.ModeInput.SelectionChanged += (_, _) => UpdateMode();
            content.GenerateButton.Click += (_, _) => Generate();

            var dialog = new AppContentDialog
            {
                Title = "Password generator",
                Content = content,
                PrimaryButtonText = "Use password",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary
            };
            dialog.PrimaryButtonClick += (_, args) => args.Cancel = string.IsNullOrEmpty(generated);
            UpdateMode();
            var result = await lifetime.ShowAsync(dialog, cancellationToken);
            content.GeneratedText.Text = string.Empty;
            cancellationToken.ThrowIfCancellationRequested();
            return result == ContentDialogResult.Primary ? generated : null;
        }
        finally
        {
            generated = string.Empty;
            dialogGate.Release();
        }
    }
}
