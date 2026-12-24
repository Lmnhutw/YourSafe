[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$ProcessId,
    [Parameter(Mandatory)][string]$TestDirectory,
    [string]$WinAppPath = 'winapp',
    [string]$CaptureLabel = 'current',
    [switch]$LayoutsOnly,
    [switch]$SecurityCenterOnly,
    [switch]$GridOnly,
    [ValidateRange(900, 4096)][int]$ExpectedLogicalWidth,
    [switch]$RequireHighContrast,
    [switch]$SkipScreenshots,
    [switch]$VerifyGridPreferencesAfterRelaunch
)

# Run against an already unlocked DEBUG app using Create_opt_in_disposable_ui_vault.
# The DEBUG title-bar marker must match TestDirectory before any UI interaction.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (@($GridOnly, $LayoutsOnly, $VerifyGridPreferencesAfterRelaunch, $SecurityCenterOnly | Where-Object { $_ }).Count -gt 1) {
    throw 'Choose only one appearance test mode.'
}
$testRoot = [System.IO.Path]::TrimEndingDirectorySeparator((Resolve-Path -LiteralPath $TestDirectory).Path)
$testProcess = Get-Process -Id $ProcessId
[IntPtr]$windowHandle = $testProcess.MainWindowHandle
if ($windowHandle -eq [IntPtr]::Zero) { throw 'The supplied process has no main window.' }
$null = Get-Command $WinAppPath -ErrorAction Stop
$results = [System.Collections.Generic.List[object]]::new()
$captures = [System.Collections.Generic.List[string]]::new()
$captureName = $CaptureLabel -replace '[^A-Za-z0-9_-]', '_'
$outputDirectory = Join-Path $testRoot 'ui-results'
$preferencesPath = Join-Path $testRoot 'appearance.json'
$reportPath = Join-Path $outputDirectory "appearance-ui-$captureName.json"
$gridLayout = $null
$draftTitle = "Appearance UI draft $([Guid]::NewGuid().ToString('N'))"
$savedTitle = "Appearance UI saved $([Guid]::NewGuid().ToString('N'))"

function Ui {
    # ComboBox/context-menu popups have their own HWND; keep them in the marked PID scope.
    $target = if ($args[0] -eq 'screenshot') { @('-w', $windowHandle.ToInt64()) } else { @('-a', $ProcessId) }
    $output = & $WinAppPath ui @args @target --json 2>&1
    $exitCode = $LASTEXITCODE
    $json = ($output -join [Environment]::NewLine) | ConvertFrom-Json
    if ($args[0] -eq 'wait-for' -and $json.timedOut) { throw "UI condition timed out: $($args -join ' ')" }
    if ($exitCode -ne 0 -and -not ($exitCode -eq 1 -and $args[0] -eq 'search' -and $json.matchCount -eq 0)) {
        throw "WinApp $($args[0]) [$($args[1])] failed ($exitCode): $output"
    }
    return $json
}

function Matches([string]$Selector) {
    return @((Ui search $Selector --max 100).matches | Where-Object { -not $_.isOffscreen } | ForEach-Object {
        foreach ($property in @('automationId', 'name')) {
            if (-not $_.PSObject.Properties[$property]) { Add-Member -InputObject $_ -NotePropertyName $property -NotePropertyValue '' }
        }
        $_
    })
}

function EnsureForeground([string]$Id = 'TogglePaneButton') {
    Ui focus $Id | Out-Null
}

function VisibleItem([string]$Name, [string]$Type) {
    $deadline = [DateTime]::UtcNow.AddSeconds(5)
    do {
        $item = @(Matches $Name | Where-Object { $_.name -eq $Name -and $_.type -eq $Type }) | Select-Object -Last 1
        if ($null -ne $item) { return $item }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Visible $Type '$Name' was not found."
}

function SelectCombo([string]$Id, [string]$Value) {
    EnsureForeground $Id
    if ((Ui get-value $Id).text -eq $Value) { return }
    Ui invoke $Id | Out-Null
    $option = VisibleItem $Value ListItem
    Ui focus $option.selector | Out-Null
    Ui click $option.selector | Out-Null
    Ui wait-for $Id -p ExpandCollapseState --value Collapsed -t 5000 | Out-Null
    Ui wait-for $Id --value $Value -t 5000 | Out-Null
}

function Reveal([string]$Id) {
    Ui scroll-into-view $Id | Out-Null
    $deadline = [DateTime]::UtcNow.AddSeconds(5)
    do {
        if (@(Matches $Id | Where-Object { $_.width -gt 0 -and $_.height -gt 0 }).Count -gt 0) { return }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Element '$Id' has no visible, nonzero bounds after scrolling."
}

function Capture([string]$Name) {
    if ($SkipScreenshots) { return }
    $path = Join-Path $outputDirectory "$captureName-$Name.png"
    Start-Sleep -Milliseconds 150
    Ui screenshot --capture-screen -o $path | Out-Null
    $captures.Add($path)
}

function Test([string]$Name, [scriptblock]$Action, [switch]$Grid) {
    if ($GridOnly -and -not $Grid) { return }
    try {
        & $Action | Out-Null
        $results.Add(@{ name = $Name; status = 'PASS' })
        Write-Host "PASS: $Name"
    }
    catch {
        $results.Add(@{ name = $Name; status = 'FAIL'; detail = $_.Exception.Message })
        throw
    }
}

function AssertThemePreference([string]$Theme) {
    $preferences = Get-Content -LiteralPath $preferencesPath -Raw | ConvertFrom-Json
    if ($preferences.Theme -ne $Theme) { throw 'The persisted theme does not match the selected theme.' }
}

function VisibleGridElement([string]$Id) {
    Ui wait-for $Id -t 5000 | Out-Null
    $element = @(Matches $Id | Where-Object { $_.automationId -eq $Id -and $_.width -gt 0 -and $_.height -gt 0 }) | Select-Object -First 1
    if ($null -eq $element) { throw "No visible grid element: $Id." }
    return $element
}

function GridTitleWidth {
    $actionsHeader = VisibleGridElement CredentialActionsHeader
    $titleGrip = VisibleGridElement ResizeCredentialTitle
    return ($titleGrip.x - $actionsHeader.x) * 96.0 / $windowEnvironment.dpi
}

function SetGridDensity([string]$Value) {
    Ui invoke NavSettings | Out-Null
    SelectCombo CmbCredentialDensity $Value
    Ui invoke NavVault | Out-Null
}

function AssertFirstVisibleCredential([string]$Title) {
    $deadline = [DateTime]::UtcNow.AddSeconds(5)
    do {
        $first = @(Matches 'Test account' | Where-Object { $_.automationId -like 'CredentialRow_*' -and $_.height -gt 0 }) |
            Sort-Object { [double]$_.y } | Select-Object -First 1
        if ($null -ne $first -and $first.name -ceq $Title) { return }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "The first visible credential is not '$Title'."
}

function CloseColumns {
    if (@(Matches ColumnVisibilityUsername).Count -gt 0) {
        EnsureForeground ColumnVisibilityUsername
        Ui send-keys escape --via send-input | Out-Null
        Ui wait-for ColumnVisibilityUsername --gone -t 5000 | Out-Null
    }
}

function OpenGroupMenu([string]$Id, [string]$Action) {
    EnsureForeground
    Ui invoke NavVault | Out-Null
    Ui wait-for $Id -t 5000 | Out-Null
    Ui click $Id --right | Out-Null
    $item = VisibleItem $Action MenuItem
    Ui invoke $item.selector | Out-Null
}

function OpenGroupColor([string]$Id) {
    OpenGroupMenu $Id 'Change group color'
    Ui wait-for GroupColorPicker -t 5000 | Out-Null
    AssertDialogButtons -ExpectSecondary
}

function AssertDialogButtons([switch]$ExpectSecondary) {
    $deadline = [DateTime]::UtcNow.AddSeconds(3)
    do {
        $primary = VisibleButton PrimaryButton
        $cancel = VisibleButton CloseButton
        $ordered = $cancel.x + $cancel.width -le $primary.x -and [Math]::Abs($cancel.y - $primary.y) -le 2
        if (-not $ordered) { Start-Sleep -Milliseconds 100 }
    } while (-not $ordered -and [DateTime]::UtcNow -lt $deadline)
    if (-not $ordered) { throw 'Cancel must be left of Primary in the same footer row.' }
    if ($ExpectSecondary) {
        $secondary = VisibleButton SecondaryButton
        if ($secondary.x -lt $cancel.x + $cancel.width -or $secondary.x + $secondary.width -gt $primary.x) {
            throw 'Secondary must be between Cancel and Primary.'
        }
    }
}

function VisibleButton([string]$Id) {
    $buttons = @(Matches $Id | Where-Object { $_.automationId -eq $Id } | Group-Object selector | ForEach-Object { $_.Group[0] })
    if ($buttons.Count -ne 1) { throw "Expected one visible modal button: $Id" }
    return $buttons[0]
}

function RenameGroup([string]$Id, [string]$Name) {
    OpenGroupMenu $Id 'Rename group'
    Ui wait-for TxtTabName -t 5000 | Out-Null
    AssertDialogButtons
    Ui set-value TxtTabName $Name | Out-Null
    Ui invoke PrimaryButton | Out-Null
    Ui wait-for TxtTabName --gone -t 5000 | Out-Null
}

# Fail closed: a real vault/app without the matching DEBUG marker is never driven.
Ui wait-for YourSafeDisposableUiTest -p HelpText --value $testRoot -t 5000 | Out-Null
if ((Ui get-property YourSafeDisposableUiTest -p HelpText).properties.HelpText -ne $testRoot) {
    throw 'Disposable vault marker mismatch.'
}
Ui invoke NavVault | Out-Null
if ((Ui get-property TogglePaneButton -p Name).properties.Name -eq 'Close Navigation') { Ui invoke TogglePaneButton | Out-Null }
Ui wait-for BtnLockVault -p Name --value 'Lock vault' -t 5000 | Out-Null
New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null

if (-not ('AppearanceUiEnvironment' -as [type])) {
    Add-Type @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class AppearanceUiEnvironment {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct Contrast { public uint Size, Flags; public IntPtr Scheme; }
    [DllImport("user32.dll", SetLastError = true)] public static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint size, ref Contrast contrast, uint flags);
    public static bool IsHighContrast() {
        var contrast = new Contrast { Size = (uint)Marshal.SizeOf<Contrast>() };
        if (!SystemParametersInfo(0x0042, contrast.Size, ref contrast, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return (contrast.Flags & 1) != 0;
    }
}
'@
}
$windowBounds = [AppearanceUiEnvironment+Rect]::new()
if (-not [AppearanceUiEnvironment]::GetWindowRect($windowHandle, [ref]$windowBounds)) { throw 'Cannot read the marked window bounds.' }
$windowDpi = [AppearanceUiEnvironment]::GetDpiForWindow($windowHandle)
if ($windowDpi -eq 0) { throw 'Cannot read the marked window DPI.' }
$windowEnvironment = @{
    physicalWidth = $windowBounds.Right - $windowBounds.Left
    physicalHeight = $windowBounds.Bottom - $windowBounds.Top
    dpi = $windowDpi
    logicalWidth = ($windowBounds.Right - $windowBounds.Left) * 96.0 / $windowDpi
    logicalHeight = ($windowBounds.Bottom - $windowBounds.Top) * 96.0 / $windowDpi
    highContrast = [AppearanceUiEnvironment]::IsHighContrast()
}

try {
    if ($ExpectedLogicalWidth -and [Math]::Abs($windowEnvironment.logicalWidth - $ExpectedLogicalWidth) -gt 2) {
        throw "Expected a $ExpectedLogicalWidth DIP window; actual width is $($windowEnvironment.logicalWidth) DIP."
    }
    if ($RequireHighContrast -and -not $windowEnvironment.highContrast) { throw 'A Windows Contrast theme must already be active for this batch.' }
    if ($VerifyGridPreferencesAfterRelaunch) {
        $baselinePath = $reportPath
        $reportPath = Join-Path $outputDirectory "appearance-ui-$captureName-relaunch.json"
        Test 'Grid width, visibility and density are restored after app restart' {
            $baseline = Get-Content -LiteralPath $baselinePath -Raw | ConvertFrom-Json
            if ($baseline.processId -eq $ProcessId -or $null -eq $baseline.gridLayout -or
                @($baseline.results | Where-Object { $_.status -ne 'PASS' }).Count -ne 0) {
                throw 'Start a new marked process after completing the original appearance batch.'
            }
            Ui invoke NavSettings | Out-Null
            Ui wait-for CmbCredentialDensity --value Compact -t 5000 | Out-Null
            Ui invoke NavVault | Out-Null
            if (@(Matches SortCredentialUsername).Count -ne 0) { throw 'The hidden Username column reappeared.' }
            Ui invoke BtnCredentialColumns | Out-Null
            Ui wait-for ColumnVisibilityUsername --value Off -t 5000 | Out-Null
            CloseColumns
            if ([Math]::Abs((GridTitleWidth) - $baseline.gridLayout.titleWidthDip) -gt 2) {
                throw 'The visible Title grip did not return to its saved width.'
            }
        }
    }
    elseif ($SecurityCenterOnly) {
        $themes = if ($RequireHighContrast) { @('System') } else { @('Light', 'Dark') }
        foreach ($theme in $themes) {
            Test "$theme Security Center shows protection status without secrets" {
                Ui invoke NavSettings | Out-Null
                SelectCombo CmbAppTheme $theme
                Ui invoke NavSecurityCheck | Out-Null
                Ui focus BtnRunSecurityCheck | Out-Null
                Ui invoke BtnRunSecurityCheck | Out-Null
                Ui wait-for BtnRunSecurityCheck -p IsEnabled --value True -t 10000 | Out-Null
                $summary = foreach ($field in 'Vault', 'Password', 'SignIn', 'Hello', 'Recovery', 'Backup', 'Deadline', 'SessionEnd') {
                    $value = (Ui get-property "Protection$field" -p Name).properties.Name
                    if ([string]::IsNullOrWhiteSpace($value)) { throw "Missing protection field $field" }
                    $value
                }
                if ($summary -match 'JBSWY3DPEHPK3PXP|synthetic-test-password|correct horse battery staple') {
                    throw 'Synthetic secret found in the security summary.'
                }
            }
        }
    }
    elseif ($LayoutsOnly) {
        $themes = if ($RequireHighContrast) { @('System') } else { @('Light', 'Dark') }
        foreach ($theme in $themes) {
            Test "$theme new workspace layouts and keyboard tooltips remain reachable" {
                Ui invoke NavSettings | Out-Null
                SelectCombo CmbAppTheme $theme
                Reveal CmbVaultDuration
                Capture "$theme-settings-security"
                Reveal BtnSaveSecuritySettings
                Capture "$theme-settings-security-actions"
                Ui invoke NavHashTool | Out-Null
                Ui invoke HashModeGenerate | Out-Null
                if ((Ui get-value ChkGenerateHash).text -eq 'On') { Ui invoke ChkGenerateHash | Out-Null }
                Reveal CmbToolPasswordType
                Ui wait-for BtnCopyToolGeneratedPassword -p IsEnabled --value False -t 5000 | Out-Null
                Capture "$theme-generator-options"
                Reveal TxtToolGeneratedPassword
                Capture "$theme-generator-output"
                Ui invoke NavVault | Out-Null
                Ui invoke BtnAddItem | Out-Null
                Ui wait-for TxtEditorTitle -t 5000 | Out-Null
                Reveal TxtEditorTitle
                Capture "$theme-editor-fields"
                Reveal BtnEditorRecoveryHelp
                EnsureForeground BtnEditorRecoveryHelp
                Ui send-keys enter --target BtnEditorRecoveryHelp --via send-input | Out-Null
                Ui wait-for 'Use the recovery codes supplied by the website. Enter at least two different codes, one per line or separated by commas. For example: 1234-5678, 8765-4321. You can leave this field empty.' -t 5000 | Out-Null
                Capture "$theme-recovery-keyboard-help"
                Reveal BtnEditorAuthenticatorHelp
                EnsureForeground BtnEditorAuthenticatorHelp
                Ui send-keys enter --target BtnEditorAuthenticatorHelp --via send-input | Out-Null
                Ui wait-for "Add the website's Authenticator setup key or setup link to generate its authenticator codes. This is optional and separate from your YourSafe sign-in Authenticator. Changes are kept when you save the item." -t 5000 | Out-Null
                Capture "$theme-authenticator-keyboard-help"
                Reveal BtnCancelItem
                Ui invoke BtnCancelItem | Out-Null
                Ui wait-for TxtEditorTitle --gone -t 5000 | Out-Null
            }
        }
    }
    else {
    Test 'Background changes apply and persist while buttons remain fixed blue' {
        Ui invoke NavSettings | Out-Null
        Ui wait-for CmbAppTheme -t 5000 | Out-Null
        SelectCombo CmbAppTheme Light
        AssertThemePreference Light
        if (@(Matches CmbGroupTabPlacement).Count -ne 0) { throw 'The legacy Vault layout setting remains visible.' }
        Capture '01-light-blue'
        SelectCombo CmbAppTheme Dark
        AssertThemePreference Dark
        Capture '02-dark-blue'
    }
    Test 'Password protection has a readable explanation without expanding a section' {
        Reveal BtnPasswordProtectionHelp
        EnsureForeground BtnPasswordProtectionHelp
        Ui hover BtnPasswordProtectionHelp --dwell-time 1500 | Out-Null
        $help = @(Matches 'makes guessing your password harder' | Where-Object { $_.type -eq 'Text' }) | Select-Object -First 1
        if ($null -eq $help) { throw 'Password protection explanation is missing.' }
        Ui hover CurrentMasterPassword | Out-Null
        if ((Ui wait-for $help.selector --gone -t 5000).timedOut) { throw 'Password protection explanation did not dismiss.' }
    }
    Test 'All chip is selected by default and has no group actions' {
        Ui invoke NavVault | Out-Null
        Ui wait-for Group_All --value On -t 5000 | Out-Null
        EnsureForeground Group_All
        Ui click Group_All --right | Out-Null
        Start-Sleep -Milliseconds 300
        if (@(Matches 'Rename group' | Where-Object { $_.type -eq 'MenuItem' }).Count -gt 0 -or
            @(Matches 'Change group color' | Where-Object { $_.type -eq 'MenuItem' }).Count -gt 0) {
            throw 'The default All chip exposes group actions.'
        }
        Ui invoke Group_All | Out-Null
        Ui wait-for Group_All --value On -t 5000 | Out-Null
        if ((Ui get-property Group_All -p Name).properties.Name -ne 'All') { throw 'The default chip name must remain All.' }
    }
    Test 'Inline sort changes visible row order and remains active when its column is hidden' {
        if (@(Matches CmbVaultSort).Count -ne 0) { throw 'The Vault sort dropdown remains visible.' }
        foreach ($selector in @('SortCredentialPassword', 'SortCredentialTwoFactor', 'ResizeCredentialActions')) {
            if (@(Matches $selector | Where-Object { $_.automationId -eq $selector }).Count -ne 0) {
                throw "Unexpected grid interaction: $selector."
            }
        }
        foreach ($column in @('Username', 'Notes', 'Updated')) {
            Ui wait-for "SortCredential$column" -p HelpText --value 'Not sorted' -t 5000 | Out-Null
        }
        Ui set-value TxtVaultSearch 'Test account' | Out-Null
        AssertFirstVisibleCredential 'Test account 00 with a long title'
        Ui invoke SortCredentialTitle | Out-Null
        Ui wait-for SortCredentialTitle -p HelpText --value 'Sorted descending' -t 5000 | Out-Null
        AssertFirstVisibleCredential 'Test account 19 with a long title'
        Ui invoke SortCredentialUsername | Out-Null
        Ui wait-for SortCredentialUsername -p HelpText --value 'Sorted ascending' -t 5000 | Out-Null
        Ui invoke BtnCredentialColumns | Out-Null
        Ui wait-for ColumnVisibilityUsername --value On -t 5000 | Out-Null
        Ui invoke ColumnVisibilityUsername | Out-Null
        CloseColumns
        Ui wait-for SortCredentialUsername --gone -t 5000 | Out-Null
        Ui wait-for SortCredentialTitle -p HelpText --value 'Not sorted' -t 5000 | Out-Null
        Ui invoke SortCredentialTitle | Out-Null
        AssertFirstVisibleCredential 'Test account 00 with a long title'
        Ui invoke BtnClearVaultFilters | Out-Null
    } -Grid
    Test 'Resize and density apply to the grid and persist with column visibility' {
        Ui set-value TxtVaultSearch 'Test account 00 with a long title' | Out-Null
        $edit = @(Matches 'Edit item' | Where-Object { $_.automationId -like 'Edit_*' }) | Select-Object -First 1
        if ($null -eq $edit) { throw 'The disposable credential was not available.' }
        $rowId = $edit.automationId -replace '^Edit_', 'CredentialRow_'
        if (@(Matches CmbCredentialDensity).Count -ne 0) { throw 'The Density control remains on the Vault toolbar.' }
        SetGridDensity Standard
        $standardHeight = (VisibleGridElement $rowId).height
        SetGridDensity Comfortable
        $comfortableHeight = (VisibleGridElement $rowId).height
        SetGridDensity Compact
        $compactHeight = (VisibleGridElement $rowId).height
        if ($compactHeight -ge $standardHeight -or $standardHeight -ge $comfortableHeight) {
            throw 'Density choices did not change the visible row height in the expected order.'
        }
        $before = GridTitleWidth
        $grip = VisibleGridElement ResizeCredentialTitle
        $endX = [int]($grip.x + ($grip.width / 2) + (48 * $windowEnvironment.dpi / 96.0))
        $endY = [int]($grip.y + ($grip.height / 2))
        EnsureForeground ResizeCredentialTitle
        Ui drag ResizeCredentialTitle "$endX,$endY" | Out-Null
        $titleWidth = GridTitleWidth
        if ($titleWidth - $before -lt 30) { throw 'Dragging the Title resize grip did not widen the column.' }
        $preferences = Get-Content -LiteralPath $preferencesPath -Raw | ConvertFrom-Json
        if ($preferences.Grid.Density -ne 'Compact' -or 'Username' -notin $preferences.Grid.HiddenColumns -or
            $preferences.Grid.Widths.Title -le 0) {
            throw 'Grid preferences did not save the selected density, hidden column and resized width.'
        }
        $script:gridLayout = @{ titleWidthDip = $titleWidth }
        Capture '06-compact-grid'
        Ui invoke NavSettings | Out-Null
        Ui wait-for CmbCredentialDensity --value Compact -t 5000 | Out-Null
        Ui invoke NavVault | Out-Null
        if ([Math]::Abs((GridTitleWidth) - $titleWidth) -gt 2) { throw 'The Title width changed after navigating back to the Vault.' }
        Ui invoke BtnClearVaultFilters | Out-Null
    } -Grid
    Test 'Group chip color uses the context menu and survives a vault refresh' {
        Ui invoke NavVault | Out-Null
        Ui invoke Group_All | Out-Null
        $group = @(Matches Work | Where-Object { $_.name -eq 'Work' -and $_.automationId -like 'Group_*' }) | Select-Object -First 1
        if ($null -eq $group) { throw 'The disposable Work chip was not found.' }
        $script:workGroupId = $group.automationId
        OpenGroupColor $script:workGroupId
        Ui set-value TxtGroupColorHex '#FF0000' | Out-Null
        Ui wait-for PrimaryButton -p IsEnabled --value True -t 5000 | Out-Null
        Ui invoke PrimaryButton | Out-Null
        Ui wait-for GroupColorPicker --gone -t 5000 | Out-Null
        Ui invoke $script:workGroupId | Out-Null
        Capture '09-work-red-buttons-blue'
        OpenGroupColor $script:workGroupId
        Ui wait-for TxtGroupColorHex --value '#FF0000' -t 5000 | Out-Null
        Ui set-value TxtGroupColorHex '#00AAFF' | Out-Null
        Ui invoke CloseButton | Out-Null
        Ui wait-for GroupColorPicker --gone -t 5000 | Out-Null
        OpenGroupColor $script:workGroupId
        Ui wait-for TxtGroupColorHex --value '#FF0000' -t 5000 | Out-Null
        Ui invoke SecondaryButton | Out-Null
        Ui wait-for GroupColorPicker --gone -t 5000 | Out-Null
        OpenGroupColor $script:workGroupId
        if ((Ui get-value TxtGroupColorHex).text -eq '#FF0000') { throw 'Reset retained the custom group color.' }
        Ui invoke CloseButton | Out-Null
        Ui wait-for GroupColorPicker --gone -t 5000 | Out-Null
        Capture '10-work-reset'
    }
    Test 'Rename group updates the chip label and preserves its identity' {
        RenameGroup $script:workGroupId 'Work renamed'
        Ui wait-for $script:workGroupId -p Name --value 'Work renamed' -t 5000 | Out-Null
        OpenGroupMenu $script:workGroupId 'Rename group'
        Ui wait-for TxtTabName --value 'Work renamed' -t 5000 | Out-Null
        Ui invoke CloseButton | Out-Null
        Ui wait-for TxtTabName --gone -t 5000 | Out-Null
        Capture '11-work-renamed'
        RenameGroup $script:workGroupId Work

    }
    Test 'Sidebar switches from Trash to Vault and updates navigation selection' {
        Ui invoke NavTrash | Out-Null
        Ui wait-for TxtTrashTitle -t 5000 | Out-Null
        Ui wait-for NavTrash -p IsSelected --value True -t 5000 | Out-Null
        Ui invoke NavVault | Out-Null
        Ui wait-for BtnAddItem -t 5000 | Out-Null
        Ui wait-for NavVault -p IsSelected --value True -t 5000 | Out-Null
    }
    Test 'Editor validation stays visible and Ctrl+N preserves the draft' {
        Ui invoke BtnAddItem | Out-Null
        Ui wait-for TxtEditorTitle -t 5000 | Out-Null
        Reveal BtnSaveItem
        Ui invoke BtnSaveItem | Out-Null
        Ui wait-for TxtEditorTitleError --value 'Enter a title.' -t 5000 | Out-Null
        Ui wait-for TxtEditorUsernameError --value 'Enter a username.' -t 5000 | Out-Null
        Ui wait-for TxtEditorPasswordError --value 'Enter a password.' -t 5000 | Out-Null
        Reveal TxtEditorTitleError
        Capture '12-editor-error'
        Ui set-value TxtEditorTitle $draftTitle | Out-Null
        EnsureForeground
        Ui send-keys 'ctrl+n' --target TxtEditorTitle --via send-input | Out-Null
        Ui wait-for TxtEditorTitle --value $draftTitle -t 5000 | Out-Null
    }
    Test 'Discard confirmation protects drafts and cancel returns to selected Vault' {
        Ui invoke BtnCancelItem | Out-Null
        Ui wait-for PrimaryButton -t 5000 | Out-Null
        AssertDialogButtons
        Capture '13-discard-confirmation'
        Ui invoke CloseButton | Out-Null
        Ui wait-for TxtEditorTitle --value $draftTitle -t 5000 | Out-Null
        Ui invoke BtnCancelItem | Out-Null
        Ui wait-for PrimaryButton -t 5000 | Out-Null
        Ui invoke PrimaryButton | Out-Null
        Ui wait-for BtnAddItem -t 5000 | Out-Null
        Ui wait-for NavVault -p IsSelected --value True -t 5000 | Out-Null
    }
    Test 'Rapid double-click Save creates one item and selects Vault' {
        Ui invoke BtnAddItem | Out-Null
        Ui wait-for TxtEditorTitle -t 5000 | Out-Null
        Ui set-value TxtEditorTitle $savedTitle | Out-Null
        Ui set-value TxtEditorUsername 'appearance@example.test' | Out-Null
        Ui set-value TxtEditorPassword 'synthetic-test-password' | Out-Null
        Reveal ChkEditorNoUrl
        Ui invoke ChkEditorNoUrl | Out-Null
        Reveal BtnSaveItem
        EnsureForeground BtnSaveItem
        Ui click BtnSaveItem --double | Out-Null
        Ui wait-for TxtVaultSearch -t 10000 | Out-Null
        Ui wait-for NavVault -p IsSelected --value True -t 5000 | Out-Null
        Ui set-value TxtVaultSearch $savedTitle | Out-Null
        Ui wait-for $savedTitle -t 5000 | Out-Null
        $items = @(Matches 'Edit item' | Where-Object { $_.type -eq 'Button' -and $_.automationId -like 'Edit_*' })
        if ($items.Count -ne 1) { throw "Rapid Save produced $($items.Count) matching items instead of one." }
        Capture '14-saved-item'
        Ui invoke BtnClearVaultFilters | Out-Null
    }
    Test 'System theme remains selectable and preferences survive navigation' {
        Ui invoke NavSettings | Out-Null
        SelectCombo CmbAppTheme System
        AssertThemePreference System
        Ui invoke NavVault | Out-Null
        Ui invoke NavSettings | Out-Null
        Ui wait-for CmbAppTheme --value System -t 5000 | Out-Null
        Capture '15-system-background-buttons-blue'
    }
    }
}
catch {
    if (@($results | Where-Object { $_.status -eq 'FAIL' }).Count -eq 0) {
        $results.Add(@{ name = 'Appearance environment preflight'; status = 'FAIL'; detail = $_.Exception.Message })
    }
    Write-Warning $_.Exception.Message
}
finally {
    @{
        processId = $ProcessId
        testDirectory = $testRoot
        windowEnvironment = $windowEnvironment
        layoutsOnly = [bool]$LayoutsOnly
        gridLayout = $gridLayout
        results = @($results)
        screenshots = @($captures)
        visualReviewRequired = 'Confirm filled buttons remain #204BDB outside Windows Contrast themes; Contrast themes use system brushes. Inspect text contrast, clipping, optional labels, copy-button placement, and focus/disabled states. The windowEnvironment records actual DPI, logical width and Windows Contrast status; a label alone is not verification.'
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $reportPath -Encoding utf8
}
if (@($results | Where-Object { $_.status -eq 'FAIL' }).Count -gt 0) { exit 1 }
exit 0
