#requires -Version 7.0
[CmdletBinding()]
param(
    [Guid]$Resume = [Guid]::Empty,
    [switch]$WithTpm
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path (Join-Path $PSScriptRoot '../src/PasswordTool.WinUI/bin/x64/Debug/net10.0-windows10.0.26100.0/win-x64/YourSafe.exe')).Path
$run = if ($Resume -eq [Guid]::Empty) { [Guid]::NewGuid() } else { $Resume }
$name = $run.ToString('N')
$root = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'YourSafe.PasskeyTests'
$dir = Join-Path $root $name
$marker = Join-Path $dir 'qualification-mode.txt'
if ($Resume -eq [Guid]::Empty) {
    $null = New-Item -ItemType Directory -Path $dir
    Set-Content -LiteralPath $marker -Value $(if ($WithTpm) { 'TPM' } else { 'Standard' })
}
$mode = (Get-Content -LiteralPath $marker -Raw).Trim()
if ($mode -notin 'TPM','Standard') { throw 'Unknown test profile.' }
foreach ($path in $root,$dir) {
    if ((Get-Item -Force -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'A test profile cannot use a reparse point.'
    }
}
$environment = @{
    PASSWORDTOOL_UI_TEST_DIRECTORY = $dir
    YOURSAFE_TEST_PASSKEYS = '1'
    YOURSAFE_TEST_PASSKEY_TPM = if ($mode -eq 'TPM') { $name } else { $null }
}
$saved = @{}
try {
    foreach ($key in $environment.Keys) {
        $saved[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
        [Environment]::SetEnvironmentVariable($key, $environment[$key], 'Process')
    }
    $app = Start-Process -FilePath $exe -WindowStyle Hidden -PassThru
    Write-Host "Synthetic $mode profile, PID $($app.Id). Resume after restart with:"
    Write-Host "pwsh -File scripts/Start-PasskeyQualification.ps1 -Resume $run"
}
finally {
    foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key], 'Process') }
}
