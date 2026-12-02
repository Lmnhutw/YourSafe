[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$ProcessId,
    [Parameter(Mandatory)][string]$TestDirectory,
    [string]$WinAppPath = 'winapp',
    [string]$CaptureLabel = 'current',
    [switch]$SkipScreenshots
)

# Run only against the unlocked disposable vault seeded by Create_opt_in_disposable_ui_vault.
# Repeat at the required window sizes/themes/DPI; native screenshots need separate visual review.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$testRoot = [IO.Path]::TrimEndingDirectorySeparator((Resolve-Path -LiteralPath $TestDirectory).Path)
$null = Get-Command $WinAppPath -ErrorAction Stop
$testProcess = Get-Process -Id $ProcessId
[IntPtr]$windowHandle = $testProcess.MainWindowHandle
if ($windowHandle -eq [IntPtr]::Zero) { throw 'The supplied process has no main window.' }
$outputDirectory = Join-Path $testRoot 'ui-results'
$captureName = $CaptureLabel -replace '[^A-Za-z0-9_-]', '_'
$results = [System.Collections.Generic.List[object]]::new()
$originalTitle = 'Test account 00 with a long title'
$secondTitle = 'Test account 01 with a long title'
$copyTitle = "UI check $([Guid]::NewGuid().ToString('N')) (copy)"
$clipboardSentinel = 'YOURSAFE-DISPOSABLE-VAULT-KEYBOARD'

function Ui {
    $target = if ($args[0] -eq 'screenshot') { @('-w', $windowHandle.ToInt64()) } else { @('-a', $ProcessId) }
    $output = & $WinAppPath ui @args @target --json 2>&1
    $exitCode = $LASTEXITCODE
    $json = ($output -join [Environment]::NewLine) | ConvertFrom-Json
    if ($args[0] -eq 'wait-for' -and $json.timedOut) { throw "UI condition timed out: $($args -join ' ')" }
    if ($exitCode -ne 0 -and -not ($exitCode -eq 1 -and $args[0] -eq 'search' -and $json.matchCount -eq 0)) {
        throw "WinApp $($args[0]) failed: $output"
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

function EnsureForeground {
    $output = & $WinAppPath ui list-windows --json 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Window inventory failed: $output" }
    $windows = ($output -join [Environment]::NewLine) | ConvertFrom-Json
    $target = $windows | Where-Object { $_.hwnd -eq $windowHandle.ToInt64() } | Select-Object -First 1
    if ($null -eq $target) { throw 'The test window was not found.' }
    if ($target.isForeground) { return }
    throw 'Keep the disposable test window in the foreground during native UI checks.'
}

function WaitText([string]$Text) {
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    do {
        if (@(Matches $Text).Count -gt 0) { return }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Visible text '$Text' was not found."
}

function Capture([string]$Name) {
    if ($SkipScreenshots) { return }
    Ui screenshot -o (Join-Path $outputDirectory "$Name-$captureName.png") | Out-Null
}

function WaitClipboard([string]$Expected) {
    $deadline = [DateTime]::UtcNow.AddSeconds(5)
    do {
        if ((Get-Clipboard -Raw) -ceq $Expected) { return }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'Clipboard did not contain the expected synthetic value.'
}

function Button([string]$Name, [string]$DialogElement) {
    EnsureForeground
    if ($Name -in @('Close', 'Cancel')) {
        WaitText $DialogElement
        Ui invoke CloseButton | Out-Null
        $deadline = [DateTime]::UtcNow.AddSeconds(5)
        do {
            if (@(Matches $DialogElement).Count -eq 0) { return }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
        throw "Dialog element '$DialogElement' remained visible after closing."
    }
    if ($Name -in @('Move', 'Move to Trash')) { Ui invoke PrimaryButton | Out-Null; return }
    Ui wait-for $Name -t 5000 | Out-Null
    $buttons = @(Matches $Name | Where-Object { $_.type -eq 'Button' -and $_.name -eq $Name })
    $button = $buttons | Select-Object -Last 1
    if ($null -eq $button) { throw "Visible button '$Name' was not found." }
    Ui invoke $button.selector | Out-Null
}

function Menu([string]$MoreId, [string]$Action) {
    EnsureForeground
    WaitText $MoreId
    Start-Sleep -Milliseconds 200
    Ui invoke $MoreId | Out-Null
    Ui wait-for $Action -t 5000 | Out-Null
    $item = @(Matches $Action | Where-Object { $_.type -eq 'MenuItem' -and $_.name -eq $Action }) | Select-Object -First 1
    if ($null -eq $item) { throw "Menu item '$Action' was not found." }
    Ui invoke $item.selector | Out-Null
}

function Test([string]$Name, [scriptblock]$Action) {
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

function MoveTestItem([string]$ExpectedGroup, [string]$NextGroup) {
    Menu $script:originalMore 'Move to group'
    WaitText 'Move to group'
    $picker = @(Matches 'Group' | Where-Object { $_.type -eq 'ComboBox' }) | Select-Object -Last 1
    if ($null -eq $picker) { throw 'Move dialog group picker was not found.' }
    Ui wait-for $picker.selector --value $ExpectedGroup -t 5000 | Out-Null
    Ui invoke $picker.selector | Out-Null
    $option = @(Matches $NextGroup | Where-Object { $_.name -eq $NextGroup -and $_.type -eq 'ListItem' }) | Select-Object -Last 1
    if ($null -eq $option) { throw "Group option '$NextGroup' was not found." }
    Ui invoke $option.selector | Out-Null
    Button 'Move'
    Ui wait-for $script:originalMore -t 5000 | Out-Null
}

function SelectTrashItem {
    EnsureForeground
    $item = @(Matches $copyTitle | Where-Object { $_.type -in @('ListItem', 'DataItem') }) | Select-Object -First 1
    if ($null -eq $item) { throw 'The Trash item was not found.' }
    Ui invoke $item.selector | Out-Null
    Start-Sleep -Milliseconds 200
}

# Fail closed before any action, including the permanent-delete test.
Ui wait-for YourSafeDisposableUiTest -p HelpText --value $testRoot -t 5000 | Out-Null
if ((Ui get-property YourSafeDisposableUiTest -p HelpText).properties.HelpText -ne $testRoot) {
    throw 'Disposable vault marker mismatch.'
}
New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null

try {
    Test 'All is selected by default and Clear resets a search' {
        EnsureForeground
        Ui invoke 'NavVault' | Out-Null
        Ui wait-for Group_All --value On -t 5000 | Out-Null
        Ui wait-for ChkVaultFavorites --value Off -t 5000 | Out-Null
        Ui wait-for SortCredentialTitle -p HelpText --value 'Sorted ascending' -t 5000 | Out-Null
        Ui wait-for 'BtnClearVaultFilters' -p IsEnabled --value False -t 5000 | Out-Null
        Ui set-value TxtVaultSearch $originalTitle | Out-Null
        Ui wait-for 'BtnClearVaultFilters' -p IsEnabled --value True -t 5000 | Out-Null
        Ui wait-for $originalTitle -t 5000 | Out-Null
        $script:originalMore = @(Matches 'More item actions' | Where-Object { $_.automationId -like 'More_*' })[0].automationId
        $script:originalRow = $script:originalMore -replace '^More_', 'CredentialRow_'
        $script:originalEdit = $script:originalMore -replace '^More_', 'Edit_'
        Ui invoke 'BtnClearVaultFilters' | Out-Null
        Ui wait-for 'BtnClearVaultFilters' -p IsEnabled --value False -t 5000 | Out-Null
        Capture 'vault'
    }
    Test 'Group chips preserve search, Favorites and sorting in either order' {
        $work = @(Matches Work | Where-Object { $_.name -eq 'Work' -and $_.automationId -like 'Group_*' }) | Select-Object -First 1
        if ($null -eq $work) { throw 'The disposable Work chip was not found.' }
        $emptyGroupName = "Empty UI group $([Guid]::NewGuid().ToString('N').Substring(0, 8))"
        Ui invoke BtnAddGroup | Out-Null
        Ui wait-for TxtNewGroupName -t 5000 | Out-Null
        Ui set-value TxtNewGroupName $emptyGroupName | Out-Null
        Ui invoke PrimaryButton | Out-Null
        Ui wait-for TxtNewGroupName --gone -t 5000 | Out-Null
        EnsureForeground
        Ui send-keys end --target Group_All --via send-input | Out-Null
        $emptyGroup = @(Matches $emptyGroupName | Where-Object { $_.name -eq $emptyGroupName -and $_.automationId -like 'Group_*' }) | Select-Object -First 1
        if ($null -eq $emptyGroup) { throw 'The empty group chip was not found.' }

        Ui invoke Group_All | Out-Null
        Ui set-value TxtVaultSearch $originalTitle | Out-Null
        Ui wait-for $script:originalMore -t 5000 | Out-Null
        Ui invoke $emptyGroup.automationId | Out-Null
        Ui wait-for $emptyGroup.automationId --value On -t 5000 | Out-Null
        Ui wait-for Group_All --value Off -t 5000 | Out-Null
        Ui wait-for TxtVaultSearch --value $originalTitle -t 5000 | Out-Null
        Ui wait-for $script:originalMore --gone -t 5000 | Out-Null
        Ui invoke $work.automationId | Out-Null
        Ui wait-for $work.automationId --value On -t 5000 | Out-Null
        Ui wait-for TxtVaultSearch --value $originalTitle -t 5000 | Out-Null
        Ui wait-for $script:originalMore -t 5000 | Out-Null
        Ui invoke $script:originalEdit | Out-Null
        Ui wait-for TxtEditorTitle --value $originalTitle -t 5000 | Out-Null
        if ((Ui get-property ChkEditorFavorite -p ToggleState).properties.ToggleState -eq 'Off') {
            Ui invoke ChkEditorFavorite | Out-Null
        }
        Ui wait-for ChkEditorFavorite --value On -t 5000 | Out-Null
        Ui invoke BtnSaveItem | Out-Null
        Ui wait-for TxtVaultSearch -t 5000 | Out-Null

        Ui set-value TxtVaultSearch 'Test account' | Out-Null
        Ui wait-for $secondTitle -t 5000 | Out-Null
        Ui invoke ChkVaultFavorites | Out-Null
        Ui wait-for ChkVaultFavorites --value On -t 5000 | Out-Null
        Ui wait-for $script:originalMore -t 5000 | Out-Null
        Ui wait-for $secondTitle --gone -t 5000 | Out-Null
        Ui invoke SortCredentialTitle | Out-Null
        Ui wait-for SortCredentialTitle -p HelpText --value 'Sorted descending' -t 5000 | Out-Null
        Ui invoke Group_All | Out-Null
        Ui wait-for Group_All --value On -t 5000 | Out-Null
        Ui wait-for TxtVaultSearch --value 'Test account' -t 5000 | Out-Null
        Ui wait-for ChkVaultFavorites --value On -t 5000 | Out-Null
        Ui wait-for SortCredentialTitle -p HelpText --value 'Sorted descending' -t 5000 | Out-Null
        Ui wait-for $script:originalMore -t 5000 | Out-Null
        Ui wait-for $secondTitle --gone -t 5000 | Out-Null

        Ui invoke BtnClearVaultFilters | Out-Null
        Ui wait-for ChkVaultFavorites --value Off -t 5000 | Out-Null
        Ui wait-for Group_All --value On -t 5000 | Out-Null
        Ui wait-for SortCredentialTitle -p HelpText --value 'Sorted ascending' -t 5000 | Out-Null
        Ui wait-for BtnClearVaultFilters -p IsEnabled --value False -t 5000 | Out-Null
        Ui invoke SortCredentialTitle | Out-Null
        Ui wait-for BtnClearVaultFilters -p IsEnabled --value True -t 5000 | Out-Null
        Ui invoke BtnClearVaultFilters | Out-Null
        Ui wait-for SortCredentialTitle -p HelpText --value 'Sorted ascending' -t 5000 | Out-Null
    }
    Test 'Arrow keys select the next credential and Enter opens that row' {
        EnsureForeground
        Ui set-value TxtVaultSearch 'Test account' | Out-Null
        Ui wait-for $secondTitle -t 5000 | Out-Null
        Ui send-keys down --target $script:originalRow --via send-input | Out-Null
        Ui send-keys enter --via send-input | Out-Null
        Ui wait-for TxtEditorTitle --value $secondTitle -t 5000 | Out-Null
        Ui invoke BtnCancelItem | Out-Null
        Ui wait-for TxtVaultSearch -t 5000 | Out-Null
    }
    Test 'Credential copy shortcuts respect row focus and the search field' {
        EnsureForeground
        Ui set-value TxtVaultSearch $originalTitle | Out-Null
        Ui wait-for $script:originalRow -t 5000 | Out-Null
        try {
            Set-Clipboard -Value $clipboardSentinel
            Ui send-keys 'ctrl+shift+u' --target $script:originalRow --via send-input | Out-Null
            WaitClipboard 'user@example.test'
            Ui send-keys 'ctrl+shift+p' --target $script:originalRow --via send-input | Out-Null
            WaitClipboard 'synthetic-test-password'
            Set-Clipboard -Value $clipboardSentinel
            Ui send-keys 'ctrl+shift+p' --target TxtVaultSearch --via send-input | Out-Null
            if ((Get-Clipboard -Raw) -cne $clipboardSentinel) { throw 'Password copy intercepted input in Search.' }
        }
        finally {
            if ((Get-Clipboard -Raw) -cin @($clipboardSentinel, 'user@example.test', 'synthetic-test-password')) { Set-Clipboard -Value '' }
        }
    }
    Test 'View details is read-only and reveals no password automatically' {
        Menu $script:originalMore 'View details'
        Ui wait-for CloseButton -t 5000 | Out-Null
        WaitText 'View details'
        if (@(Matches 'TxtEditorTitle').Count -ne 0 -or @(Matches 'synthetic-test-password').Count -ne 0) {
            throw 'View details opened an editor or exposed a password without reveal.'
        }
        Capture 'details'
        Button 'Close' 'View details'
    }
    Test 'Password History is available in the menu' {
        Menu $script:originalMore 'History'
        WaitText 'No previous'
        Button 'Close' 'No previous'
    }
    Test 'Duplicate cancellation creates no item' {
        Menu $script:originalMore 'Duplicate'
        Ui wait-for 'TxtEditorTitle' --value "$originalTitle (copy)" -t 5000 | Out-Null
        Ui set-value 'TxtEditorTitle' $copyTitle | Out-Null
        Ui invoke 'BtnCancelItem' | Out-Null
        Ui set-value 'TxtVaultSearch' $copyTitle | Out-Null
        if (@(Matches 'More item actions').Count -ne 0) { throw 'Cancelled duplicate was saved.' }
        Ui set-value 'TxtVaultSearch' $originalTitle | Out-Null
    }
    Test 'Duplicate Save creates a distinct item ID' {
        Menu $script:originalMore 'Duplicate'
        Ui wait-for 'TxtEditorTitle' --value "$originalTitle (copy)" -t 5000 | Out-Null
        Ui set-value 'TxtEditorTitle' $copyTitle | Out-Null
        Ui invoke 'BtnSaveItem' | Out-Null
        Ui wait-for 'TxtVaultSearch' -t 5000 | Out-Null
        Ui set-value 'TxtVaultSearch' $copyTitle | Out-Null
        Ui wait-for $copyTitle -t 5000 | Out-Null
        $script:copyMore = @(Matches 'More item actions' | Where-Object { $_.automationId -like 'More_*' })[0].automationId
        if ($script:copyMore -eq $script:originalMore) { throw 'Duplicate reused the original item ID.' }
        Ui set-value 'TxtVaultSearch' $originalTitle | Out-Null
    }
    Test 'Move to All and back to Work persists the selected group' {
        MoveTestItem 'Work' 'All'
        MoveTestItem 'All' 'Work'
        Menu $script:originalMore 'Move to group'
        $picker = @(Matches 'Group' | Where-Object { $_.type -eq 'ComboBox' }) | Select-Object -Last 1
        Ui wait-for $picker.selector --value Work -t 5000 | Out-Null
        Button 'Cancel' $picker.selector
    }
    Test 'Delete moves to Trash and Restore returns the same item' {
        Ui set-value 'TxtVaultSearch' $copyTitle | Out-Null
        Menu $script:copyMore 'Delete'
        Button 'Move to Trash'
        Ui wait-for $script:copyMore --gone -t 5000 | Out-Null
        Ui invoke 'NavTrash' | Out-Null
        Ui wait-for $copyTitle -t 5000 | Out-Null
        SelectTrashItem
        Ui invoke BtnRestoreTrashSelected | Out-Null
        Ui wait-for PrimaryButton -p Name --value 'Restore' -t 5000 | Out-Null
        Ui invoke PrimaryButton | Out-Null
        Ui wait-for $copyTitle --gone -t 5000 | Out-Null
        Ui invoke 'NavVault' | Out-Null
        Ui wait-for $script:copyMore -t 5000 | Out-Null
    }
    Test 'Permanent delete requires confirmation and cancellation preserves Trash' {
        Menu $script:copyMore 'Delete'
        Button 'Move to Trash'
        Ui invoke 'NavTrash' | Out-Null
        Ui wait-for $copyTitle -t 5000 | Out-Null
        SelectTrashItem
        Ui invoke BtnDeleteTrashSelected | Out-Null
        WaitText 'This cannot be undone'
        Button 'Cancel' 'This cannot be undone'
        Ui wait-for $copyTitle -t 5000 | Out-Null
        Ui invoke BtnDeleteTrashSelected | Out-Null
        WaitText 'This cannot be undone'
        Ui invoke PrimaryButton | Out-Null
        Ui wait-for $copyTitle --gone -t 5000 | Out-Null
        Ui invoke 'NavVault' | Out-Null
        Ui invoke 'BtnClearVaultFilters' | Out-Null
    }
    Test 'Vault status follows lock and unlock and a cancelled copy stays locked' {
        Ui wait-for TxtVaultLockStatus --value 'Vault unlocked' -t 5000 | Out-Null
        Ui wait-for TxtVaultLockHint --value 'locks in' --contains -t 5000 | Out-Null
        Ui invoke 'BtnLockVault' | Out-Null
        Ui wait-for BtnLockVault -p Name --value 'Unlock vault' -t 5000 | Out-Null
        Ui wait-for TxtVaultLockStatus --value 'Vault locked' -t 5000 | Out-Null
        Ui wait-for TxtVaultLockHint --value 'Master Password' --contains -t 5000 | Out-Null
        Ui set-value TxtVaultSearch $originalTitle | Out-Null
        Ui wait-for $script:originalRow -t 5000 | Out-Null
        EnsureForeground
        try {
            Set-Clipboard -Value $clipboardSentinel
            Ui send-keys 'ctrl+shift+p' --target $script:originalRow --via send-input | Out-Null
            Ui wait-for TxtUnlockMasterPassword -t 5000 | Out-Null
            Button 'Cancel' 'TxtUnlockMasterPassword'
            Ui wait-for BtnLockVault -p Name --value 'Unlock vault' -t 5000 | Out-Null
            if ((Get-Clipboard -Raw) -cne $clipboardSentinel) { throw 'Cancelled password copy changed the clipboard.' }
        }
        finally {
            if ((Get-Clipboard -Raw) -ceq $clipboardSentinel) { Set-Clipboard -Value '' }
        }
        Ui invoke BtnClearVaultFilters | Out-Null
        Ui invoke BtnLockVault | Out-Null
        Ui wait-for TxtUnlockMasterPassword -t 5000 | Out-Null
        Ui set-value TxtUnlockMasterPassword 'correct horse battery staple' | Out-Null
        Ui invoke PrimaryButton | Out-Null
        Ui wait-for TxtUnlockMasterPassword --gone -t 15000 | Out-Null
        Ui wait-for BtnLockVault -p Name --value 'Lock vault' -t 15000 | Out-Null
        Ui wait-for TxtVaultLockStatus --value 'Vault unlocked' -t 5000 | Out-Null
        if (@(Matches 'Digit 1 of 6').Count -ne 0) { throw 'Table re-unlock asked for a second login code.' }
        Ui wait-for 'BtnClearVaultFilters' -p IsEnabled --value False -t 5000 | Out-Null
    }
}
catch { Write-Warning $_.Exception.Message }
finally {
    $results | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $outputDirectory "vault-ui-$captureName.json") -Encoding utf8
}
if (@($results | Where-Object { $_.status -eq 'FAIL' }).Count -gt 0) { exit 1 }
