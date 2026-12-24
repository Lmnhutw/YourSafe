using Microsoft.Windows.Storage.Pickers;
using PasswordTool.Presentation;

namespace PasswordTool_WinUI;

internal sealed class WinAppFilePickerService : IFilePickerService
{
    public Task<string?> PickOpenPathAsync(CancellationToken cancellationToken = default) =>
        OpenAsync(["*"], cancellationToken);

    public Task<string?> PickImportPathAsync(bool csv, CancellationToken cancellationToken = default) =>
        OpenAsync(csv ? [".csv"] : [".yoursafe", ".json"], cancellationToken);

    private static async Task<string?> OpenAsync(string[] extensions, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var picker = new FileOpenPicker(App.Window.AppWindow.Id);
        foreach (var extension in extensions) picker.FileTypeFilter.Add(extension);
        var result = await picker.PickSingleFileAsync();
        cancellationToken.ThrowIfCancellationRequested();
        return result?.Path;
    }

    public async Task<string?> PickSavePathAsync(
        string suggestedFileName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var picker = new FileSavePicker(App.Window.AppWindow.Id)
        {
            SuggestedFileName = suggestedFileName
        };
        var extension = Path.GetExtension(suggestedFileName);
        if (string.Equals(extension, ".csv", StringComparison.OrdinalIgnoreCase))
            picker.FileTypeChoices.Add("CSV logins", [".csv"]);
        else
            picker.FileTypeChoices.Add("YourSafe encrypted backup", [".yoursafe"]);
        var result = await picker.PickSaveFileAsync();
        cancellationToken.ThrowIfCancellationRequested();
        return result?.Path;
    }
}
