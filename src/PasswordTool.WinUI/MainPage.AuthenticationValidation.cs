using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PasswordTool.Core.Services;
using PasswordTool.Presentation;

namespace PasswordTool_WinUI;

public sealed partial class MainPage
{
    private TextBlock masterPasswordError = null!;
    private TextBlock newMasterPasswordError = null!;
    private TextBlock confirmMasterPasswordError = null!;
    private TextBlock authenticatorSetupError = null!;
    private TextBlock recoveryPasswordError = null!;

    private void InitializeAuthenticationValidation()
    {
        masterPasswordError = TxtMasterPasswordError;
        newMasterPasswordError = TxtNewMasterPasswordError;
        confirmMasterPasswordError = TxtConfirmMasterPasswordError;
        authenticatorSetupError = TxtAuthenticatorSetupError;
        recoveryPasswordError = TxtRecoveryPasswordError;
        MasterPasswordInput.PasswordChanged += (_, _) =>
        {
            ViewModel.MasterPasswordError = string.Empty;
            InlineValidation.ClearError(MasterPasswordInput, masterPasswordError);
        };
        NewMasterPasswordInput.PasswordChanged += (_, _) =>
        {
            InlineValidation.ClearError(NewMasterPasswordInput, newMasterPasswordError);
            UpdateFirstLaunchPasswordFeedback(NewMasterPasswordInput.Password);
        };
        ConfirmMasterPasswordInput.PasswordChanged += (_, _) => InlineValidation.ClearError(ConfirmMasterPasswordInput, confirmMasterPasswordError);
        AuthenticatorConfirmationInput.CodeChanged += (_, _) => InlineValidation.ClearError(AuthenticatorConfirmationInput, authenticatorSetupError);
        RecoveryPassphraseInput.PasswordChanged += (_, _) =>
        {
            if (ViewModel.FlowState == AppFlowState.Recover) ViewModel.InvalidateRecoveryPreview();
            ViewModel.RecoveryPasswordError = string.Empty;
            InlineValidation.ClearError(RecoveryPassphraseInput, recoveryPasswordError);
        };
    }

    private void UpdateFirstLaunchPasswordFeedback(string password)
    {
        var strength = passwordGenerator.EstimatePasswordStrength(password);
        var level = strength.Rating switch
        {
            "Empty" => 0,
            "Weak" => 1,
            "Normal" => 2,
            "Good" => 3,
            _ => 4
        };

        MasterPasswordStrengthText.Text = level == 0 ? "Enter a password" : $"Estimated strength: {strength.Rating}";
        MasterPasswordStrengthFirst.Visibility = BoolToVisibility(level >= 1);
        MasterPasswordStrengthSecond.Visibility = BoolToVisibility(level >= 2);
        MasterPasswordStrengthThird.Visibility = BoolToVisibility(level >= 3);
        MasterPasswordStrengthFourth.Visibility = BoolToVisibility(level >= 4);

        MasterPasswordLengthMark.Text = password.Length >= 12 ? "✓" : "•";
        MasterPasswordCaseMark.Text = password.Any(char.IsUpper) && password.Any(char.IsLower) ? "✓" : "•";
        MasterPasswordNumberMark.Text = password.Any(char.IsDigit) ? "✓" : "•";
        MasterPasswordSymbolMark.Text = password.Any(character => char.IsPunctuation(character) || char.IsSymbol(character)) ? "✓" : "•";
    }

    private void RefreshAuthenticationValidation()
    {
        if (ViewModel.MasterPasswordError.Length > 0)
            InlineValidation.SetError(MasterPasswordInput, masterPasswordError, ViewModel.MasterPasswordError);
        if (ViewModel.RecoveryPasswordError.Length > 0)
            InlineValidation.SetError(RecoveryPassphraseInput, recoveryPasswordError, ViewModel.RecoveryPasswordError);
    }

    private bool ValidateFirstLaunchPassword()
    {
        InlineValidation.ClearError(NewMasterPasswordInput, newMasterPasswordError);
        InlineValidation.ClearError(ConfirmMasterPasswordInput, confirmMasterPasswordError);
        try { MasterPasswordService.ValidateNewMasterPassword(NewMasterPasswordInput.Password); }
        catch (ArgumentException)
        {
            InlineValidation.SetError(NewMasterPasswordInput, newMasterPasswordError,
                "Use a Master Password with at least 12 characters.");
            return false;
        }
        if (string.Equals(NewMasterPasswordInput.Password, ConfirmMasterPasswordInput.Password, StringComparison.Ordinal)) return true;
        InlineValidation.SetError(ConfirmMasterPasswordInput, confirmMasterPasswordError, "The Master Passwords do not match.");
        return false;
    }
}
