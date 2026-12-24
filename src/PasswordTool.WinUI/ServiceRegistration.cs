using Microsoft.Extensions.DependencyInjection;
using PasswordTool.Core.Abstractions;
using PasswordTool.Core.Inspection;
using PasswordTool.Core.Registry;
using PasswordTool.Core.Services;
using PasswordTool.Presentation;

namespace PasswordTool_WinUI;

internal static class ServiceRegistration
{
    public static ServiceProvider Build()
    {
        var services = new ServiceCollection();
#if DEBUG
        var testDirectory = Environment.GetEnvironmentVariable("PASSWORDTOOL_UI_TEST_DIRECTORY");
        if (!string.IsNullOrWhiteSpace(testDirectory))
            services.AddSingleton(new VaultService(new VaultStorageService(testDirectory), new EncryptionService(), new TotpService(),
                device: PlatformDeviceKey.PasskeyTestDevice()));
        else
#endif
            services.AddSingleton(_ => new VaultService(new VaultStorageService(), new EncryptionService(), new TotpService(),
                device: PlatformDeviceKey.TryCreate()));
        services.AddSingleton<TotpService>();
        services.AddSingleton<PasswordGeneratorService>();
        services.AddSingleton<DialogLifetime>();
        services.AddSingleton<AutofillApprovalService>();
        services.AddSingleton<AppearanceService>();
        services.AddSingleton<SiteIconCache>();
        services.AddSingleton<IPasswordHasherRegistry, PasswordHasherRegistry>();
        services.AddSingleton<PasswordHasherFactory>();
        services.AddSingleton<PasswordHashInspector>();
        services.AddSingleton<IVaultOperationRunner, VaultOperationRunner>();
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IUserErrorMapper, UserErrorMapper>();
        services.AddSingleton<ISensitiveClipboardService, SensitiveClipboardService>();
        services.AddSingleton<NavigationDialogService>();
        services.AddSingleton<IUserDialogService>(provider => provider.GetRequiredService<NavigationDialogService>());
        services.AddSingleton<IFilePickerService, WinAppFilePickerService>();
        services.AddSingleton<ISystemLockMonitor, SystemLockMonitor>();
        services.AddSingleton<PasswordGeneratorDialogService>();
#if DEBUG || YOURSAFE_HELLO_VERIFIED
        services.AddSingleton<IWindowsHelloProvider, WindowsHelloProvider>();
#endif
        services.AddSingleton<AppFlowCoordinator>();
        services.AddSingleton<VaultWorkspaceViewModel>();
        services.AddSingleton<HashToolViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<BackupViewModel>();
        services.AddSingleton<SecurityCheckViewModel>();
        services.AddSingleton<TrashViewModel>();
        services.AddSingleton<ShellViewModel>();
        return services.BuildServiceProvider();
    }
}
