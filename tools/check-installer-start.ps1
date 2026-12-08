<#
.SYNOPSIS
Judges, without installing it, the MSI -Msi from the package's own tables (G3, F1, N8, G31, E1, E3):
- Start step: one custom action runs the installed ImageStash.Windows.exe from the install folder with no argument, so
  the start is a launch by hand; it is immediate and impersonates, asynchronous with its result ignored, sequenced after
  InstallFinalize and RemoveExistingProducts, and its condition holds for install, upgrade, repair and same-product run
  and for no removal, naming no property but REMOVE.
- Rollback-safe upgrade and same-version replacement: MajorUpgrade enables AllowSameVersionUpgrades (VersionMaxInclusive
  on WIX_UPGRADE_DETECTED, downgrade still refused) and sequences RemoveExistingProducts immediately after
  InstallInitialize inside the rollback transaction with no intervening action (ICE63).
- Close-and-wait: SetWixQuietExecCmdLine and immediate CloseImageStash run unconditionally after LaunchConditions and
  before InstallValidate, InstallInitialize, RemoveExistingProducts, RemoveFiles and InstallFiles, terminating any
  running ImageStash.Windows in the user's session and waiting boundedly for its process handles to exit without
  touching %LOCALAPPDATA%\ImageStash or the Run key; its script, formatted as Windows Installer formats it before
  handing it to PowerShell, parses.
Prints an ok or FAIL line per judgement and exits with the number that failed. The release check's assets phase runs it
on each MSI it builds; it needs no desktop.

.EXAMPLE
powershell.exe -NoProfile -File tools/check-installer-start.ps1 -Msi $env:TEMP\ImageStash-assets\ImageStash-0.2.2-win-x64.msi
#>
param(
    [Parameter(Mandatory)] [string] $Msi
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'msi-tables.ps1')
$failed = 0

function Check([bool] $held, [string] $what) {
    if ($held) { Write-Host "ok   $what" } else { Write-Host "FAIL $what"; $script:failed++ }
}

# Windows Installer's custom action type bits, as WiX 6.0.2 names them (WindowsInstallerConstants.MsidbCustomActionType*).
$exeInDirectory = 0x22   # Exe (0x2) with its working folder in Source (Directory, 0x20)
$continue = 0x40         # its result ignored
$async = 0x80            # not waited for (with Continue, not even at the end of the install)
$inScript = 0x400        # deferred into the install script
$noImpersonate = 0x800   # run as the installer's own account
$commandLine = '"[INSTALLFOLDER]ImageStash.Windows.exe"'
$someProduct = '{00000000-0000-0000-0000-000000000001}'

# What the installer is doing, the properties Windows Installer sets for it, and whether the step must run then.
$cases = @(
    @{ What = 'a first install'; Properties = @{}; Runs = $true },
    @{ What = 'an upgrade, seen from the newer package'; Properties = @{ WIX_UPGRADE_DETECTED = $someProduct }; Runs = $true },
    @{ What = 'a repair (msiexec /fa)'; Properties = @{ Installed = '1'; REINSTALL = 'ALL'; REINSTALLMODE = 'a' }; Runs = $true },
    @{ What = 'a run over the installed version'; Properties = @{ Installed = '1' }; Runs = $true },
    @{ What = 'an uninstall'; Properties = @{ Installed = '1'; REMOVE = 'ALL' }; Runs = $false },
    @{ What = "this version's removal inside a later upgrade"; Properties = @{ Installed = '1'; REMOVE = 'ALL'; UPGRADINGPRODUCTCODE = $someProduct }; Runs = $false }
)
$caseProperties = @($cases | ForEach-Object { $_.Properties.Keys } | Sort-Object -Unique)

# Whether <condition> holds with each case's properties set, as the package's own session evaluates it: an empty
# condition always holds. The session ignores this PC's state and runs no action.
function ConditionHolds([string] $msi, [string] $condition) {
    $session = Com $installer 'OpenPackage' 'InvokeMethod' @($msi, [object] 1)
    try {
        foreach ($case in $cases) {
            foreach ($name in $caseProperties) {
                $value = if ($case.Properties.ContainsKey($name)) { $case.Properties[$name] } else { '' }
                # Cast: a name that came through a pipeline reaches COM wrapped, which it refuses as a type mismatch.
                $null = Com $session 'Property' 'SetProperty' @([string] $name, [string] $value)
            }
            # 0 false, 1 true, 2 no condition, 3 a condition that does not parse.
            $result = if ($condition) { [int] (Com $session 'EvaluateCondition' 'InvokeMethod' @($condition)) } else { 2 }
            @{ Case = $case; Runs = (($result -eq 1) -or ($result -eq 2)); Result = $result }
        }
    }
    finally {
        $null = [Runtime.InteropServices.Marshal]::FinalReleaseComObject($session)
    }
}

# Each judgement of the package's start step; a missing step or sequence row ends the judging there.
function JudgeStart([string] $package) {
    $name = Split-Path $package -Leaf
    $starts = @(MsiRows $package 'SELECT Action, Type, Source, Target FROM CustomAction' | Where-Object { "$($_[3])" -match 'ImageStash\.Windows\.exe' })
    Check ($starts.Count -eq 1) "${name}: one custom action starts ImageStash.Windows.exe: $(@($starts | ForEach-Object { $_[0] }) -join ', ')"
    if ($starts.Count -ne 1) { return }
    $action, $typeText, $source, $target = $starts[0]
    $type = [int] $typeText
    Check ((($type -band 0x3F) -eq $exeInDirectory) -and ($source -eq 'INSTALLFOLDER') -and ($target -ceq $commandLine)) "${name}: $action runs $commandLine from INSTALLFOLDER, the installed executable with no argument (G3): type $type, source $source, target $target"
    Check (($type -band ($async -bor $continue)) -eq ($async -bor $continue)) "${name}: $action is not waited for and its result is ignored, so the install ends while ImageStash runs, or cannot start (G3): type $type"
    Check (($type -band ($inScript -bor $noImpersonate)) -eq 0) "${name}: $action is immediate and impersonates, so it runs as the signed-in user (F1, F6): type $type"
    $sequence = @(MsiRows $package 'SELECT Action, Condition, Sequence FROM InstallExecuteSequence')
    $step = @($sequence | Where-Object { $_[0] -eq $action })
    $finalize = @($sequence | Where-Object { $_[0] -eq 'InstallFinalize' })
    Check (($step.Count -eq 1) -and ($finalize.Count -eq 1) -and ([int] $step[0][2] -gt [int] $finalize[0][2])) "${name}: $action is in InstallExecuteSequence after InstallFinalize, once the new files are in place (G3, G31): $(@($step | ForEach-Object { $_[2] }) -join ', ') after $(@($finalize | ForEach-Object { $_[2] }) -join ', ')"
    # The earlier version's removal ends any running copy by name, so a start before it would be ended there.
    $removal = @($sequence | Where-Object { $_[0] -eq 'RemoveExistingProducts' })
    Check (($step.Count -eq 1) -and ($removal.Count -eq 1) -and ([int] $step[0][2] -gt [int] $removal[0][2])) "${name}: $action comes after RemoveExistingProducts, so an upgrade's removal of the earlier version cannot end the copy it starts (G3): $(@($step | ForEach-Object { $_[2] }) -join ', ') after $(@($removal | ForEach-Object { $_[2] }) -join ', ')"
    if ($step.Count -ne 1) { return }
    $condition = "$($step[0][1])"
    foreach ($judged in (ConditionHolds $package $condition)) {
        $must = if ($judged.Case.Runs) { 'runs' } else { 'does not run' }
        Check ((@(0, 1, 2) -contains $judged.Result) -and ($judged.Runs -eq $judged.Case.Runs)) "${name}: on $($judged.Case.What), $action $must (G3): condition '$condition' evaluates $($judged.Result)"
    }
    # Every property the condition names, its quoted strings and operators left out: none may switch the step off.
    $named = @([regex]::Matches(($condition -replace '"[^"]*"', ''), '[A-Za-z_][A-Za-z0-9_.]*') | ForEach-Object { $_.Value } | Where-Object { @('NOT', 'AND', 'OR', 'XOR', 'EQV', 'IMP') -notcontains $_.ToUpperInvariant() } | Sort-Object -Unique)
    Check (($named -join ',') -ceq 'REMOVE') "${name}: the condition names no property but REMOVE, so nothing else can skip the start (G3): $($named -join ', ')"
}

# Rollback-safe upgrade sequence, AllowSameVersionUpgrades Upgrade table attributes, and close-and-wait ordering.
function JudgeUpgradeAndClose([string] $package) {
    $name = Split-Path $package -Leaf
    $version = MsiProperty $package 'ProductVersion'
    $versionMaxInclusive = 0x0200
    $versionMinInclusive = 0x0100
    $onlyDetect = 0x0002

    $upgrades = @(MsiRows $package 'SELECT VersionMin, VersionMax, Attributes, ActionProperty FROM Upgrade')
    $up = @($upgrades | Where-Object { $_[3] -eq 'WIX_UPGRADE_DETECTED' })
    $down = @($upgrades | Where-Object { $_[3] -eq 'WIX_DOWNGRADE_DETECTED' })
    Check (($up.Count -eq 1) -and ($up[0][1] -eq $version) -and (([int] $up[0][2] -band $versionMaxInclusive) -ne 0) -and (([int] $up[0][2] -band $onlyDetect) -eq 0)) "${name}: Upgrade table enables AllowSameVersionUpgrades (VersionMaxInclusive, not OnlyDetect) for WIX_UPGRADE_DETECTED at $version (F1, N8, G31): $(@($up | ForEach-Object { "$($_[1])/$($_[2])" }) -join ', ')"
    Check (($down.Count -eq 1) -and ($down[0][0] -eq $version) -and (([int] $down[0][2] -band $onlyDetect) -ne 0) -and (([int] $down[0][2] -band $versionMinInclusive) -eq 0)) "${name}: Upgrade table still blocks downgrades below $version without blocking same-version upgrades (F1, G31): $(@($down | ForEach-Object { "$($_[0])/$($_[2])" }) -join ', ')"
    $launchConds = @(MsiRows $package 'SELECT Condition, Description FROM LaunchCondition' | Where-Object { $_[0] -match 'WIX_DOWNGRADE_DETECTED' })
    Check ($launchConds.Count -eq 1) "${name}: LaunchCondition enforces WIX_DOWNGRADE_DETECTED refusal (F1, G31): $(@($launchConds | ForEach-Object { $_[0] }) -join ', ')"

    $actions = @(MsiRows $package 'SELECT Action, Type, Source, Target FROM CustomAction')
    $setClose = @($actions | Where-Object { $_[0] -eq 'SetWixQuietExecCmdLine' })
    $closeAction = @($actions | Where-Object { $_[0] -eq 'CloseImageStash' })
    Check (($closeAction.Count -eq 1) -and (([int] $closeAction[0][1] -band 0x3F) -eq 1) -and (([int] $closeAction[0][1] -band $inScript) -eq 0) -and (([int] $closeAction[0][1] -band $noImpersonate) -eq 0) -and (([int] $closeAction[0][1] -band $continue) -eq 0) -and ($closeAction[0][2] -match '^Wix4UtilCA_\w+$') -and ($closeAction[0][3] -ceq 'WixQuietExec')) "${name}: CloseImageStash is an immediate, impersonating, checked WixQuietExec action (F1, G3, E3): $(@($closeAction | ForEach-Object { "$($_[1])/$($_[2])/$($_[3])" }) -join ', ')"
    Check (($setClose.Count -eq 1) -and ([int] $setClose[0][1] -eq 51) -and ($setClose[0][2] -ceq 'WixQuietExecCmdLine') -and ($setClose[0][3] -ceq '"[SystemFolder]WindowsPowerShell\v1.0\powershell.exe" [CloseImageStashArgs]')) "${name}: SetWixQuietExecCmdLine configures WixQuietExecCmdLine from CloseImageStashArgs without naming ImageStash.Windows.exe: $(@($setClose | ForEach-Object { "$($_[1])/$($_[2])/$($_[3])" }) -join ', ')"
    $closeArgs = MsiProperty $package 'CloseImageStashArgs'
    $argsOk = ($null -ne $closeArgs) -and
        $closeArgs.Contains('ImageStash.Windows') -and
        (-not $closeArgs.Contains('ImageStash.Windows.exe')) -and
        $closeArgs.Contains('SessionId') -and
        $closeArgs.Contains('Kill()') -and
        $closeArgs.Contains('WaitForExit') -and
        $closeArgs.Contains('5000') -and
        $closeArgs.Contains('CloseImageStash: exited') -and
        $closeArgs.Contains('CloseImageStash: timed out') -and
        $closeArgs.Contains('exit 1') -and
        ($closeArgs -notmatch 'LOCALAPPDATA|CurrentVersion\\Run')
    Check $argsOk "${name}: CloseImageStashArgs ends and waits boundedly (5 s) for ImageStash.Windows handles in the user's session, fails on timeout, and touches neither LOCALAPPDATA nor Run (E1, G3, G29, E3)"
    # SetWixQuietExecCmdLine puts the script in verbatim and WixQuietExec formats the command line again before running
    # it, so what PowerShell parses is the script formatted twice; an empty {} dropped there fails every install (1603).
    $handed = MsiFormatted $package '[CloseImageStashArgs]' 2
    $script = if ($handed -match '-Command "(.*)"$') { $Matches[1] } else { '' }
    $tokens = $null
    $errors = $null
    $null = [Management.Automation.Language.Parser]::ParseInput($script, [ref] $tokens, [ref] $errors)
    Check (($script -ne '') -and ($errors.Count -eq 0)) "${name}: the close-and-wait script, formatted twice as Windows Installer hands it to PowerShell, parses (F1, G3): $(if ($script -eq '') { 'no -Command found' } else { "$($errors.Count) error(s) $(@($errors | ForEach-Object { $_.Message }) -join '; ')" })"

    $sequence = @(MsiRows $package 'SELECT Action, Condition, Sequence FROM InstallExecuteSequence')
    $seqOf = @{}
    $condOf = @{}
    foreach ($row in $sequence) {
        $seqOf[$row[0]] = [int] $row[2]
        $condOf[$row[0]] = "$($row[1])"
    }
    $ordered = $seqOf.ContainsKey('LaunchConditions') -and
        $seqOf.ContainsKey('SetWixQuietExecCmdLine') -and
        $seqOf.ContainsKey('CloseImageStash') -and
        $seqOf.ContainsKey('InstallValidate') -and
        $seqOf.ContainsKey('InstallInitialize') -and
        $seqOf.ContainsKey('RemoveExistingProducts') -and
        $seqOf.ContainsKey('RemoveFiles') -and
        $seqOf.ContainsKey('InstallFiles') -and
        $seqOf.ContainsKey('InstallFinalize') -and
        $seqOf.ContainsKey('StartImageStash') -and
        ($seqOf['LaunchConditions'] -lt $seqOf['SetWixQuietExecCmdLine']) -and
        ($seqOf['SetWixQuietExecCmdLine'] -lt $seqOf['CloseImageStash']) -and
        ($seqOf['CloseImageStash'] -lt $seqOf['InstallValidate']) -and
        ($seqOf['InstallValidate'] -lt $seqOf['InstallInitialize']) -and
        ($seqOf['InstallInitialize'] -lt $seqOf['RemoveExistingProducts']) -and
        ($seqOf['RemoveExistingProducts'] -lt $seqOf['RemoveFiles']) -and
        ($seqOf['RemoveFiles'] -lt $seqOf['InstallFiles']) -and
        ($seqOf['InstallFiles'] -lt $seqOf['InstallFinalize']) -and
        ($seqOf['InstallFinalize'] -lt $seqOf['StartImageStash'])
    $summary = "LaunchConditions=$($seqOf['LaunchConditions']) < SetWixQuietExecCmdLine=$($seqOf['SetWixQuietExecCmdLine']) < CloseImageStash=$($seqOf['CloseImageStash']) < InstallValidate=$($seqOf['InstallValidate']) < InstallInitialize=$($seqOf['InstallInitialize']) < RemoveExistingProducts=$($seqOf['RemoveExistingProducts']) < RemoveFiles=$($seqOf['RemoveFiles']) < InstallFiles=$($seqOf['InstallFiles']) < InstallFinalize=$($seqOf['InstallFinalize']) < StartImageStash=$($seqOf['StartImageStash'])"
    Check $ordered "${name}: InstallExecuteSequence orders LaunchConditions < close-and-wait < InstallValidate < InstallInitialize < RemoveExistingProducts < RemoveFiles < InstallFiles < InstallFinalize < StartImageStash (F1, G3, G31, E3): $summary"
    $between = if ($seqOf.ContainsKey('InstallInitialize') -and $seqOf.ContainsKey('RemoveExistingProducts')) {
        @($sequence | Where-Object { ([int] $_[2] -gt $seqOf['InstallInitialize']) -and ([int] $_[2] -lt $seqOf['RemoveExistingProducts']) })
    } else {
        @(@('missing', '', ''))
    }
    Check ($between.Count -eq 0) "${name}: no action falls between InstallInitialize and RemoveExistingProducts (ICE63, F1, G31): $(@($between | ForEach-Object { "$($_[0])=$($_[2])" }) -join ', ')"
    $unconditional = $seqOf.ContainsKey('SetWixQuietExecCmdLine') -and $seqOf.ContainsKey('CloseImageStash') -and (-not $condOf['SetWixQuietExecCmdLine']) -and (-not $condOf['CloseImageStash'])
    Check $unconditional "${name}: close-and-wait steps run unconditionally across upgrade, repair, and uninstall (G3, E3): setClose='$($condOf['SetWixQuietExecCmdLine'])', close='$($condOf['CloseImageStash'])'"
}

$resolvedMsi = (Resolve-Path -LiteralPath $Msi).ProviderPath
JudgeStart $resolvedMsi
JudgeUpgradeAndClose $resolvedMsi
if ($failed -gt 0) { Write-Host "$failed check(s) failed." } else { Write-Host 'Every check held.' }
exit $failed
