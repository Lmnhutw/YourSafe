#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('SecurityCenter','Contrast','Editor','Hello','TPM')][string]$Scenario,
    [ValidateRange(900,4096)][int]$Width = 1100
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location (Join-Path $PSScriptRoot '..')
$saved = @{}
foreach ($key in 'YOURSAFE_TEST_TPM','YOURSAFE_TEST_INTERACTIVE_HELLO','PASSWORDTOOL_UI_TEST_DIRECTORY','PASSWORDTOOL_UI_TEST_WIDTH','PASSWORDTOOL_UI_TEST_VAULT_MINUTES') {
    $saved[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
}
$app = $null
try {
    if ($Scenario -in 'Hello','TPM') {
        if ($Scenario -eq 'Hello') {
            $env:YOURSAFE_TEST_INTERACTIVE_HELLO = '1'
            $name = 'Hardware_requires_fresh_consent_and_returns_the_same_session_key_twice'
        } else {
            $env:YOURSAFE_TEST_TPM = '1'
            $name = 'DeviceKeyReopensWithHardwareProtection'
        }
        dotnet test tests/PasswordTool.Presentation.Tests -c Debug --filter "FullyQualifiedName~WindowsHelloHardwareTests.$name"
        if ($LASTEXITCODE) { throw "$Scenario failed." }
        return
    }
    $exe = Resolve-Path 'src/PasswordTool.WinUI/bin/x64/Debug/net10.0-windows10.0.26100.0/win-x64/YourSafe.exe'
    $directory = [IO.Directory]::CreateTempSubdirectory('YourSafe-Phase7-').FullName
    Write-Host "Synthetic test directory $directory"
    $env:PASSWORDTOOL_UI_TEST_DIRECTORY = $directory
    $env:PASSWORDTOOL_UI_TEST_WIDTH = "$Width"
    $env:PASSWORDTOOL_UI_TEST_VAULT_MINUTES = if ($Scenario -eq 'Editor') { '1' } else { '30' }
    dotnet test tests/PasswordTool.Core.Tests --no-build -c Debug --filter FullyQualifiedName~Create_opt_in_disposable_ui_vault
    if ($LASTEXITCODE -or !(Test-Path "$directory/.storage")) { throw 'Fixture creation failed.' }
    $app = Start-Process -FilePath $exe.Path -PassThru -WindowStyle Hidden
    $target = @('-ProcessId', $app.Id, '-TestDirectory', $directory)
    Start-Sleep -Seconds 4
    pwsh -NoProfile -File scripts/AutofillTestControl.ps1 -Action signIn @target
    if ($LASTEXITCODE) { throw 'Disposable sign-in failed.' }
    if ($Scenario -eq 'Editor') {
        pwsh -NoProfile -File scripts/Test-EditorLockSecurityUi.ps1 @target -SkipScreenshots
    } else {
        $extra = @()
        if ($Scenario -eq 'Contrast') { $extra += '-RequireHighContrast' }
        pwsh -NoProfile -File scripts/Test-AppearanceUi.ps1 @target -SecurityCenterOnly -SkipScreenshots @extra
    }
    if ($LASTEXITCODE) { throw "$Scenario failed." }
}
finally {
    if ($app -and !$app.HasExited) { $null = $app.CloseMainWindow() }
    foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key], 'Process') }
    Pop-Location
}
