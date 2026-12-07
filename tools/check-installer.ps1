<#
.SYNOPSIS
Checks the release's assets and its MSI on the real PC (F1, N8, G31, F6, G3, E3, G28). The two folders
tools/build-release-assets.ps1 wrote, -Assets and -Upgrade at a higher version, each hold the published folder at its
version, the zip of that folder under ImageStash/ with the same files, the MSI at that version and SHA256SUMS.txt
matching both; and the script refuses an -Output that holds a file. Every quiet msiexec /qn call passes /norestart.
Then, from this unelevated shell: the -Assets MSI installs quietly for the signed-in user, adding no ALLUSERS, with
exactly the published files under %LOCALAPPDATA%\Programs\ImageStash, the Start Menu shortcut and the per-user
registration, and starts the installed copy itself (G3), whose first run shows pinned and writes its settings, its
stash and the Run value, the MSI's own log naming no operation on either; one picture is stashed through the tray
menu's Stash clipboard image; a second MSI at the same version with a distinct ProductCode (from -SameVersion, or built
from -Assets' published folder) replaces it with one registration, proving close-and-wait completion before file
operations in its log; the -Upgrade MSI installs over that running copy, ending it, with the upgrade's files in place,
a folder the person keeps in the install folder untouched, and starts one new copy, which shows its window as a launch
by hand does before this script starts or clicks anything, %LOCALAPPDATA%\ImageStash byte for byte as it was once that
copy settles; quit, the shortcut starts it again by hand, showing its window; started as at sign-in, it shows nothing
until a tray click, which lists the item; a deleted file comes back by msiexec /fa, which starts it again; the older
MSI is refused; the uninstall over a running copy removes every installed file, the shortcut, the registration and its
key, starts nothing, and leaves %LOCALAPPDATA%\ImageStash, the Run value, and a stash and a stray file the person kept
in the install folder as they were (G29); and, installed again with nothing of the person's in the folder, the
uninstall removes the folder whole. Exits with the number of checks that failed.

It refuses to start while ImageStash runs, while %LOCALAPPDATA%\ImageStash exists, so a person's stash is never under
it, and while ImageStash is installed or its install folder, shortcut or key exists, since its cleanup removes only
what it installed itself. It installs and removes ImageStash for the signed-in user, runs it over the real
%LOCALAPPDATA%\ImageStash and Run value, replaces the clipboard and posts clicks to the tray icon; at the end it
uninstalls what it installed, removes %LOCALAPPDATA%\ImageStash and puts back the Run value it found. Start it from
PowerShell on the interactive desktop.

.EXAMPLE
powershell.exe -NoProfile -File tools/check-installer.ps1 -Assets $env:TEMP\ImageStash-assets -Upgrade $env:TEMP\ImageStash-assets-upgrade
#>
param(
    [Parameter(Mandatory)] [string] $Assets,
    [Parameter(Mandatory)] [string] $Upgrade,
    [string] $SameVersion = ''
)
$ErrorActionPreference = 'Stop'
$failed = 0
$root = Split-Path $PSScriptRoot -Parent
$Assets = (Resolve-Path -LiteralPath $Assets).ProviderPath
$Upgrade = (Resolve-Path -LiteralPath $Upgrade).ProviderPath
if ($SameVersion) { $SameVersion = (Resolve-Path -LiteralPath $SameVersion).ProviderPath }
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\ImageStash'
$installedExe = Join-Path $installDir 'ImageStash.Windows.exe'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'ImageStash.lnk'
$appKey = 'HKCU:\Software\ImageStash'
$appData = Join-Path $env:LOCALAPPDATA 'ImageStash'
$stash = Join-Path $appData 'stash'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$work = Join-Path $env:TEMP ('ImageStash-installer-check-' + [guid]::NewGuid().ToString('N'))

. (Join-Path $PSScriptRoot 'stash-windows.ps1')
. (Join-Path $PSScriptRoot 'msi-tables.ps1')
Add-Type -AssemblyName System.Drawing, System.IO.Compression.FileSystem, UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// A picture on the clipboard as the "PNG" format alone, kept out of the clipboard history, and the copy's notification
// windows by the start of their title.
public static class InstallerDesk
{
    private delegate bool EnumProc(IntPtr window, IntPtr data);

    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint format, IntPtr memory);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr window, StringBuilder text, int length);

    private static IntPtr Global(byte[] bytes)
    {
        // GMEM_MOVEABLE, as SetClipboardData requires.
        var memory = GlobalAlloc(0x0002, new UIntPtr((uint)bytes.Length));
        Marshal.Copy(bytes, 0, GlobalLock(memory), bytes.Length);
        GlobalUnlock(memory);
        return memory;
    }

    public static bool PutPng(byte[] png)
    {
        for (var attempt = 0; !OpenClipboard(IntPtr.Zero); attempt++)
        {
            if (attempt == 100) { return false; }
            Thread.Sleep(50);
        }
        try
        {
            return EmptyClipboard()
                && SetClipboardData(RegisterClipboardFormatW("PNG"), Global(png)) != IntPtr.Zero
                && SetClipboardData(RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing"), Global(new byte[4])) != IntPtr.Zero;
        }
        finally { CloseClipboard(); }
    }

    /// <summary>Whether the process shows a window whose title starts with <paramref name="start"/>.</summary>
    public static bool ShowsTitled(int processId, string start)
    {
        var found = false;
        EnumWindows(delegate (IntPtr window, IntPtr data)
        {
            uint owner;
            GetWindowThreadProcessId(window, out owner);
            var text = new StringBuilder(512);
            GetWindowTextW(window, text, text.Capacity);
            if (owner == processId && IsWindowVisible(window) && text.ToString().StartsWith(start, StringComparison.Ordinal)) { found = true; }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
'@

function Check([bool] $held, [string] $what) {
    if ($held) { Write-Host "ok   $what" } else { Write-Host "FAIL $what"; $script:failed++ }
}

function WaitFor([scriptblock] $condition, [int] $milliseconds) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.ElapsedMilliseconds -lt $milliseconds) {
        if (& $condition) { return $true }
        Start-Sleep -Milliseconds 100
    }
    return [bool](& $condition)
}

# A file's SHA-256, read sharing whatever the running copy holds open (its store among them).
function HashOf([string] $path) {
    $stream = [IO.FileStream]::new($path, 'Open', 'Read', 'ReadWrite, Delete')
    try { [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($stream)).Replace('-', '') }
    finally { $stream.Dispose() }
}

# Every folder and file under <folder>, by its path inside it, each file with its SHA-256: equal text, equal trees.
function Tree([string] $folder) {
    if (-not (Test-Path -LiteralPath $folder)) { return '(absent)' }
    $folder = (Resolve-Path -LiteralPath $folder).ProviderPath.TrimEnd('\')
    $entries = Get-ChildItem -LiteralPath $folder -Recurse -Force | Sort-Object FullName | ForEach-Object {
        $inside = $_.FullName.Substring($folder.Length)
        if ($_.PSIsContainer) { "$inside\" } else { "$inside|$(HashOf $_.FullName)" }
    }
    @($entries) -join "`n"
}

# The tree of %LOCALAPPDATA%\ImageStash once it has stopped changing, so a running copy's own last writes are in it.
function SettledAppData {
    $now = Tree $appData
    $deadline = (Get-Date).AddSeconds(10)
    do {
        Start-Sleep -Milliseconds 500
        $previous = $now
        $now = Tree $appData
    } while (($now -ne $previous) -and ((Get-Date) -lt $deadline))
    $now
}

# The Run value as stored, its type and its data with environment variables left unexpanded; '' when absent.
function StoredRunValue {
    $key = Get-Item -Path $runKey
    if ($key.GetValueNames() -notcontains 'ImageStash') { return '' }
    '{0}|{1}' -f $key.GetValueKind('ImageStash'), $key.GetValue('ImageStash', $null, 'DoNotExpandEnvironmentNames')
}

# The product codes Windows Installer has registered, for this user or the machine, under the package's UpgradeCode;
# PowerShell unrolls the StringList it returns into those codes.
function Registered { @(Com $installer 'RelatedProducts' 'GetProperty' @($upgradeCode)) }

function ProductInfo([string] $code, [string] $property) { Com $installer 'ProductInfo' 'GetProperty' @($code, $property) }

# msiexec's exit code, waiting for it alone: Start-Process -Wait also waits for its descendants, and the copy an
# install starts never exits. Reading Handle first keeps the exit code readable once the process has gone.
function Msiexec([string] $arguments) {
    if ($arguments -notmatch '(^|\s)/norestart(\s|$)') { $arguments = "$arguments /norestart" }
    $process = Start-Process -FilePath msiexec.exe -ArgumentList $arguments -PassThru
    $null = $process.Handle
    # An install that waited for the copy it starts would never end: past five minutes the copies are ended, so the
    # run ends and its exit code fails the check instead of hanging it.
    if (-not $process.WaitForExit(300000)) {
        StopCopies
        $process.WaitForExit()
    }
    $process.ExitCode
}

# Whether Windows Installer's log of a run names no operation on %LOCALAPPDATA%\ImageStash or the Run key: what is
# there afterwards is what the copy it started wrote, as after a first run by hand (F6, F1).
function LeftToTheCopy([string] $log) {
    $operations = @(Get-Content -LiteralPath $log | Where-Object { $_ -match 'Executing op: ' })
    $touching = @($operations | Where-Object { ($_.IndexOf("$appData\", [StringComparison]::OrdinalIgnoreCase) -ge 0) -or ($_ -match 'CurrentVersion\\Run') })
    ($operations.Count -gt 0) -and ($touching.Count -eq 0)
}

# The MSI's custom actions apart from its start: the Util extension's close of a running copy, the bounded exit-wait
# step, and its reboot check. Any other could write outside what the log's operations show, so the check above holds
# only while these are all.
function OnlyKnownCustomActions([string] $msi) {
    $unknown = @(MsiRows $msi 'SELECT Action FROM CustomAction' | ForEach-Object { $_[0] } | Where-Object { $_ -notmatch '^(StartImageStash|SetWaitImageStashClosed|WaitImageStashClosed|Wix4CloseApplications_\w+|Wix4CloseApplicationsDeferred_\w+|Wix4CheckRebootRequired_\w+)$' })
    if ($unknown.Count -eq 0) { '' } else { $unknown -join ', ' }
}

# Whether Windows Installer's log of a run says it skipped the start step, its condition false.
function StartSkipped([string] $log) {
    [bool] (Select-String -LiteralPath $log -SimpleMatch 'Skipping action: StartImageStash (condition is false)' -Quiet)
}

# Windows Installer's own log: the MSI's step that ends a running copy (G3 with E3: an admitted kill) and waits for its
# process handles to finish exiting both complete before the first file operation, so they are there should Restart
# Manager not have ended the copy already at InstallValidate.
function CloseStepBeforeFiles([string] $log) {
    $lines = Get-Content -LiteralPath $log
    $ended = @($lines | Select-String -SimpleMatch 'ActionStart(Name=Wix4CloseApplicationsDeferred' | Select-Object -First 1)
    $waitStart = @($lines | Select-String -SimpleMatch 'ActionStart(Name=WaitImageStashClosed' | Select-Object -First 1)
    $waitDone = @($lines | Select-String -Pattern '^WixQuietExec:\s+WaitImageStashClosed: exited \(\d+ ms\)$' | Select-Object -First 1)
    $files = @($lines | Select-String -Pattern 'Executing op: File(Remove|Copy)\(' | Select-Object -First 1)
    ($ended.Count -eq 1) -and
        ($waitStart.Count -eq 1) -and ($ended[0].LineNumber -lt $waitStart[0].LineNumber) -and
        ($waitDone.Count -eq 1) -and ($waitStart[0].LineNumber -lt $waitDone[0].LineNumber) -and
        ($files.Count -eq 1) -and ($waitDone[0].LineNumber -lt $files[0].LineNumber)
}

function AnyCopies { @(Get-Process -Name ImageStash.Windows -ErrorAction SilentlyContinue) }

function InstalledCopies { @(AnyCopies | Where-Object { $_.Path -eq $installedExe }) }

function StopCopies {
    foreach ($process in InstalledCopies) {
        Stop-Process -Id $process.Id -Force
        $process.WaitForExit()
    }
}

# The one installed copy running, once one runs; $null when none, or more than one, runs within ten seconds.
function OneCopy {
    $null = WaitFor { (InstalledCopies).Count -eq 1 } 10000
    $copies = @(InstalledCopies)
    if ($copies.Count -eq 1) { $copies[0] } else { $null }
}

# The copy the Start Menu shortcut starts, as a person starts it; $null as OneCopy says.
function StartFromShortcut {
    Start-Process -FilePath $shortcut
    OneCopy
}

# The installed copy started as Windows starts it at sign-in, with the Run value's argument; $null as above.
function StartAsSignIn {
    Start-Process -FilePath $installedExe -ArgumentList ([StashWindows]::SignInArgument)
    OneCopy
}

# A tray click on <process>, posted once its platform window exists (a click posted before its start completes waits
# in its queue); the milliseconds until a window showed, or -1.
function SummonByTray($process) {
    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline) {
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $took = [StashWindows]::ClickTrayIcon($process.Id, 5000)
        # -1 at once: no platform window to post to yet; -1 after the wait: posted, and no window showed.
        if (($took -ge 0) -or ($clock.ElapsedMilliseconds -ge 1000)) { return $took }
        Start-Sleep -Milliseconds 100
    }
    -1
}

# The elements of <process>'s windows that UI Automation finds with <name> and <type>.
function Elements($process, [string] $name, $type) {
    $condition = [Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id),
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, $type),
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $name))
    @([Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Descendants, $condition))
}

# The one MSI in a folder build-release-assets.ps1 wrote.
function MsiIn([string] $folder) {
    $msis = @(Get-ChildItem -LiteralPath $folder -Filter 'ImageStash-*-win-x64.msi')
    if ($msis.Count -ne 1) { throw "$folder holds $($msis.Count) ImageStash-<version>-win-x64.msi files, not one" }
    $msis[0].FullName
}

# One folder build-release-assets.ps1 wrote: its version, its files, and the checks of build-release-assets.ps1's
# promises about it (the agreements on the release's assets and its version).
function ReadAssets([string] $folder) {
    $msi = MsiIn $folder
    $version = MsiProperty $msi 'ProductVersion'
    $name = "ImageStash-$version-win-x64"
    $published = Join-Path $folder 'ImageStash'
    $zip = Join-Path $folder "$name.zip"
    $listed = (@(Get-ChildItem -LiteralPath $folder -Force | ForEach-Object { $_.Name } | Sort-Object) -join ', ')
    Check ($listed -eq "ImageStash, $name.msi, $name.zip, SHA256SUMS.txt") "$folder holds ImageStash\, $name.msi, $name.zip and SHA256SUMS.txt, and nothing else: $listed"
    $fileVersion = (Get-Item -LiteralPath (Join-Path $published 'ImageStash.Windows.exe')).VersionInfo.FileVersion
    Check ($fileVersion -eq "$version.0") "its ImageStash\ImageStash.Windows.exe has FileVersion $version.0, the MSI's ProductVersion ${version}: $fileVersion"
    $product = '{0} by {1}' -f (MsiProperty $msi 'ProductName'), (MsiProperty $msi 'Manufacturer')
    Check ($product -eq 'ImageStash by Brian Wei Hao Ma') "the MSI is ImageStash by Brian Wei Hao Ma (F1, F10): $product"
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try { $entries = @($archive.Entries | ForEach-Object { $_.FullName }) }
    finally { $archive.Dispose() }
    $astray = @($entries | Where-Object { (-not $_.StartsWith('ImageStash/')) -or $_.Contains('\') -or ($_ -split '/' -contains '..') })
    Check (($entries.Count -gt 0) -and ($astray.Count -eq 0)) "the zip's $($entries.Count) entries all begin ImageStash/ and hold no backslash or .. step: $($astray | Select-Object -First 3)"
    $unzipped = Join-Path $work ('unzipped-' + $version)
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $unzipped)
    $top = (@(Get-ChildItem -LiteralPath $unzipped -Force | ForEach-Object { $_.Name }) -join ', ')
    Check (($top -eq 'ImageStash') -and ((Tree (Join-Path $unzipped 'ImageStash')) -eq (Tree $published))) "unzipped, it is one folder ImageStash, the published folder file for file by SHA-256 (F1): $top"
    $sums = [IO.File]::ReadAllText((Join-Path $folder 'SHA256SUMS.txt'))
    $expected = (@($msi, $zip | ForEach-Object { '{0}  {1}' -f (Get-FileHash -Algorithm SHA256 -LiteralPath $_).Hash.ToLowerInvariant(), (Split-Path $_ -Leaf) }) -join "`n") + "`n"
    Check ($sums -eq $expected) 'SHA256SUMS.txt holds one "<sha256>  <name>" line for the MSI and the zip, matching Get-FileHash'
    @{ Version = [version] $version; Msi = $msi; Published = $published; Files = Tree $published; UpgradeCode = MsiProperty $msi 'UpgradeCode' }
}

$upgradeCode = MsiProperty (MsiIn $Assets) 'UpgradeCode'
# The products this check may install, and so the only ones its cleanup uninstalls.
$ours = New-Object System.Collections.Generic.List[string]
$ours.Add((MsiProperty (MsiIn $Assets) 'ProductCode'))
$ours.Add((MsiProperty (MsiIn $Upgrade) 'ProductCode'))
if ($SameVersion) { $ours.Add((MsiProperty (MsiIn $SameVersion) 'ProductCode')) }
$refused = @()
if ((AnyCopies).Count -gt 0) { $refused += 'ImageStash is running; quit it from its tray menu' }
if (Test-Path -LiteralPath $appData) { $refused += "$appData exists, and the check runs ImageStash over that folder" }
if ((Registered).Count -gt 0) { $refused += 'ImageStash is installed; uninstall it from Apps' }
foreach ($path in $installDir, $shortcut, $appKey) {
    if (Test-Path -LiteralPath $path) { $refused += "$path exists, and the check removes only what it installed itself" }
}
if ($refused.Count -gt 0) {
    foreach ($reason in $refused) { Write-Host "refused: $reason" }
    Write-Host 'Run this check again once none of these holds.'
    exit 1
}
$runFound = StoredRunValue
New-Item -ItemType Directory -Path $work | Out-Null

try {
    $from = ReadAssets $Assets
    $to = ReadAssets $Upgrade
    Check ($to.Version -gt $from.Version) "-Upgrade's version $($to.Version) is above -Assets' $($from.Version)"
    Check ($to.UpgradeCode -eq $upgradeCode) "both MSIs share the UpgradeCode $upgradeCode, so the newer replaces the older"
    if ($SameVersion) {
        $sameMsiPre = MsiIn $SameVersion
        $sameVerPre = MsiProperty $sameMsiPre 'ProductVersion'
        $sameCodePre = MsiProperty $sameMsiPre 'ProductCode'
        $sameUpgradePre = MsiProperty $sameMsiPre 'UpgradeCode'
        Check (($sameVerPre -eq "$($from.Version)") -and ($sameUpgradePre -eq $upgradeCode) -and ($sameCodePre -ne (MsiProperty $from.Msi 'ProductCode'))) "-SameVersion MSI matches version $($from.Version) and UpgradeCode $upgradeCode with a distinct ProductCode: $sameVerPre / $sameUpgradePre / $sameCodePre"
    }
    if ($failed -gt 0) { throw 'the assets did not hold, so nothing is installed' }

    # The agreement's refusal: an -Output holding a file is refused by name, and nothing is written into it.
    $occupied = Join-Path $work 'occupied'
    New-Item -ItemType Directory -Path $occupied | Out-Null
    Set-Content -LiteralPath (Join-Path $occupied 'kept.txt') -Value 'already here'
    $said = Join-Path $work 'refusal.txt'
    $refusal = Start-Process -FilePath powershell.exe -ArgumentList "-NoProfile -File `"$(Join-Path $PSScriptRoot 'build-release-assets.ps1')`" -Output `"$occupied`"" -Wait -PassThru -NoNewWindow -RedirectStandardOutput (Join-Path $work 'refusal-out.txt') -RedirectStandardError $said
    # Windows PowerShell wraps the error it writes at the console's width, so the words are compared without spaces.
    $words = (Get-Content -Raw -LiteralPath $said) -replace '\s', ''
    $left = (@(Get-ChildItem -LiteralPath $occupied -Force | ForEach-Object { $_.Name }) -join ', ')
    $kept = (Get-Content -Raw -LiteralPath (Join-Path $occupied 'kept.txt')).Trim()
    Check (($refusal.ExitCode -ne 0) -and $words.Contains(($occupied -replace '\s', '')) -and ($left -eq 'kept.txt') -and ($kept -eq 'already here')) "build-release-assets.ps1 refused an -Output holding a file, by name, writing nothing there and leaving its file as it was: exit $($refusal.ExitCode), left $left"

    # F1, N8, F10: the quiet install from this unelevated shell, for the signed-in user only.
    $log = Join-Path $work 'install.log'
    $exit = Msiexec "/i `"$($from.Msi)`" /qn /norestart /l*v `"$log`""
    Check ($exit -eq 0) "msiexec /i $(Split-Path $from.Msi -Leaf) /qn /norestart exited 0 from an unelevated shell (F1): $exit"
    Check (-not (Select-String -LiteralPath $log -Pattern 'PROPERTY CHANGE: Adding ALLUSERS property' -Quiet)) 'its log never adds ALLUSERS: a per-user install, no elevation (F1)'
    Check ((Tree $installDir) -eq $from.Files) "$installDir holds exactly the published folder's files, each by SHA-256 (F1, Foundations)"
    $target = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut).TargetPath
    Check ($target -eq $installedExe) "the Start Menu shortcut $shortcut starts $installedExe`: '$target'"
    $codes = @(Registered)
    $registration = if ($codes.Count -eq 1) { '{0} {1} by {2}, assignment {3}' -f (ProductInfo $codes[0] 'InstalledProductName'), (ProductInfo $codes[0] 'VersionString'), (ProductInfo $codes[0] 'Publisher'), (ProductInfo $codes[0] 'AssignmentType') } else { "$($codes.Count) registrations" }
    Check ($registration -eq "ImageStash $($from.Version) by Brian Wei Hao Ma, assignment 0") "Windows Installer registers it once, for this user alone (assignment 0), as Apps lists it (F1, F10): $registration"
    Check (LeftToTheCopy $log) "its log names no operation on $appData or the Run value: the install leaves both to the copy it starts (F6, F1)"
    $unknown = OnlyKnownCustomActions $from.Msi
    Check ($unknown -eq '') "its only custom actions are its start, the close-and-wait of a running copy and the reboot check, none writing elsewhere (F6, F1): $unknown"

    # G3, G2, F1, G32: the install itself starts the installed copy, a first run, pinned, which makes the settings, the
    # stash and the Run value; this script starts nothing.
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $copy = OneCopy
    Check ($null -ne $copy) "the install started one copy of $installedExe, with no start from this script (G3)"
    if ($null -eq $copy) { throw 'nothing further can be checked without the installed copy running' }
    $pinned = WaitFor { [StashWindows]::Showing($copy.Id) -eq 'pinned' } 20000
    Check $pinned "on the first run its one window shows pinned (G2): '$([StashWindows]::Showing($copy.Id))' after $($clock.ElapsedMilliseconds) ms"
    Check (WaitFor { (Test-Path -LiteralPath (Join-Path $appData 'settings.json')) -and (Test-Path -LiteralPath (Join-Path $stash 'stash.db')) } 20000) "it made $appData\settings.json and stash\stash.db (F6)"
    $runValue = 'String|' + [StashWindows]::RunData($installedExe)
    Check (WaitFor { (StoredRunValue) -eq $runValue } 20000) "the Run value ImageStash names the installed executable, then the argument that marks the start at sign-in, Start with Windows on by default (F1, G32, G3): $(StoredRunValue)"

    # G13, G16, R9: one picture through the product, snapshotted only once the product has said it is in the stash.
    $picture = New-Object Drawing.Bitmap 48, 32
    $graphics = [Drawing.Graphics]::FromImage($picture)
    $graphics.Clear([Drawing.Color]::FromArgb(255, 200, 40, 160))
    $graphics.Dispose()
    $stream = New-Object IO.MemoryStream
    $picture.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
    $picture.Dispose()
    Check ([InstallerDesk]::PutPng($stream.ToArray())) 'a 48 by 32 PNG on the clipboard'
    Check ([StashWindows]::RightClickTrayIcon($copy.Id)) 'a right-click posted to the tray icon'
    $menuItem = [Windows.Automation.ControlType]::MenuItem
    $null = WaitFor { (Elements $copy 'Stash clipboard image' $menuItem).Count -eq 1 } 5000
    $entry = @(Elements $copy 'Stash clipboard image' $menuItem)
    Check ($entry.Count -eq 1) 'the tray menu offers Stash clipboard image (G34)'
    if ($entry.Count -eq 1) { $entry[0].GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
    Check (WaitFor { [InstallerDesk]::ShowsTitled($copy.Id, "Clipboard image stashed: $([char]0x201C)") } 10000) 'its notification says the picture is in the stash (G13, G16)'
    $items = @(Get-ChildItem -LiteralPath $stash -Filter '*.png' -File)
    Check ($items.Count -eq 1) "the stash root holds the item's one PNG: $($items.Name -join ', ')"
    $itemBytes = if ($items.Count -eq 1) { HashOf $items[0].FullName } else { '' }
    $beforeUpgrade = SettledAppData
    # E2 admits a stash moved anywhere Settings' Move accepts, this install folder included: it must outlive the upgrade.
    $personal = Join-Path $installDir 'kept by the person'
    New-Item -ItemType Directory -Path (Join-Path $personal 'originals') | Out-Null
    Set-Content -LiteralPath (Join-Path $personal 'stash.db') -Value 'a stash moved here'
    Set-Content -LiteralPath (Join-Path $personal 'originals\picture.png') -Value 'an original'
    $personalTree = Tree $personal

    # F1, N8, G31, G3, E3: a second MSI at the same version with a distinct ProductCode replaces the first instead of
    # registering a duplicate entry in Installed Apps, and completes close-and-wait before file operations.
    if ($SameVersion) {
        $sameMsi = MsiIn $SameVersion
    }
    else {
        $sameBuild = Join-Path $work 'same-version'
        & dotnet build (Join-Path $root 'installer\ImageStash.Installer.wixproj') -c Release --no-incremental -nologo "-p:PublishDir=$($from.Published)" "-p:Version=$($from.Version)" -o $sameBuild | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "building the same-version MSI failed with exit code $LASTEXITCODE" }
        $sameMsi = Join-Path $sameBuild 'ImageStash.msi'
    }
    $fromCode = MsiProperty $from.Msi 'ProductCode'
    $sameCode = MsiProperty $sameMsi 'ProductCode'
    $sameVer = MsiProperty $sameMsi 'ProductVersion'
    $sameUpgrade = MsiProperty $sameMsi 'UpgradeCode'
    Check (($sameVer -eq "$($from.Version)") -and ($sameUpgrade -eq $upgradeCode) -and ($sameCode -ne $fromCode)) "the same-version MSI is version $($from.Version) with UpgradeCode $upgradeCode and a distinct ProductCode ($sameCode vs $fromCode)"
    if ($sameUpgrade -ne $upgradeCode) { throw "refusing to install same-version MSI with mismatched UpgradeCode $sameUpgrade" }
    if (-not $ours.Contains($sameCode)) { $ours.Add($sameCode) }
    $earlier = $copy
    $sameStarted = Get-Date
    $log = Join-Path $work 'same-version-upgrade.log'
    $exit = Msiexec "/i `"$sameMsi`" /qn /norestart /l*v `"$log`""
    Check ($exit -eq 0) "msiexec /i same-version MSI ($sameVer) /qn /norestart over the running copy exited 0, not 3010 or 1603 (F1, N8, G31): $exit"
    Check (CloseStepBeforeFiles $log) 'its log completes close-and-wait before its first file operation (G3, E3)'
    Check (LeftToTheCopy $log) "its log names no operation on $appData or the Run value (G31, F6, F1)"
    $codes = @(Registered)
    Check (($codes.Count -eq 1) -and ($codes[0] -eq $sameCode)) "same-version upgrade leaves one registration, at the new ProductCode ($sameCode), not two (F1, N8): $($codes -join ', ')"
    $copy = OneCopy
    Check (($null -ne $copy) -and ($copy.Id -ne $earlier.Id) -and ($copy.StartTime -gt $sameStarted) -and ((AnyCopies).Count -eq 1)) "the same-version upgrade ended the running copy and started one new copy of $installedExe (G3): $(@(AnyCopies | ForEach-Object { $_.Id }) -join ', ')"
    if ($null -eq $copy) { throw 'nothing further can be checked without the installed copy running' }
    Check (WaitFor { [StashWindows]::Showing($copy.Id) -eq 'flyout' } 10000) "that copy shows the stash window above the tray as a launch by hand does (G3): '$([StashWindows]::Showing($copy.Id))'"
    Check ((Tree $personal) -eq $personalTree) "a folder the person keeps in $installDir survives the same-version upgrade, byte for byte (G31, E2)"
    Check ((SettledAppData) -eq $beforeUpgrade) "every file under $appData is byte-identical after the same-version upgrade (G31, F6, G28)"

    # G31, F6, G3, E3: the newer MSI over the running copy ends it, keeps the stash and settings byte for byte, and
    # starts the new copy, which shows its window as a launch by hand does now the first run is over.
    $earlier = $copy
    $upgradeStarted = Get-Date
    $log = Join-Path $work 'upgrade.log'
    $exit = Msiexec "/i `"$($to.Msi)`" /qn /norestart /l*v `"$log`""
    Check ($exit -eq 0) "msiexec /i $(Split-Path $to.Msi -Leaf) /qn /norestart over the running copy exited 0, not 3010 or 1603 (G31): $exit"
    Check (CloseStepBeforeFiles $log) 'its log completes close-and-wait before its first file operation (G3, E3)'
    Check (LeftToTheCopy $log) "its log names no operation on $appData or the Run value (G31, F6, F1)"
    $copy = OneCopy
    Check (($null -ne $copy) -and ($copy.Id -ne $earlier.Id) -and ($copy.StartTime -gt $upgradeStarted) -and ((AnyCopies).Count -eq 1)) "the upgrade ended the running copy and started one new copy of $installedExe, the only ImageStash.Windows process (G3): $(@(AnyCopies | ForEach-Object { $_.Id }) -join ', ')"
    if ($null -eq $copy) { throw 'nothing further can be checked without the installed copy running' }
    Check (WaitFor { [StashWindows]::Showing($copy.Id) -eq 'flyout' } 10000) "before this script starts or clicks anything, that copy shows the stash window above the tray, as a launch by hand does once the first run is over (G3): '$([StashWindows]::Showing($copy.Id))'"
    Check ((Tree $personal) -eq $personalTree) "a folder the person keeps in $installDir is there after the upgrade, byte for byte (G31, E2)"
    if (Test-Path -LiteralPath $personal) { Remove-Item -LiteralPath $personal -Recurse -Force }
    Check ((Tree $installDir) -eq $to.Files) "$installDir holds exactly the upgrade's published files, each by SHA-256 (G31)"
    $fileVersion = (Get-Item -LiteralPath $installedExe).VersionInfo.FileVersion
    Check ($fileVersion -eq "$($to.Version).0") "the installed executable's FileVersion is $($to.Version).0: $fileVersion"
    $codes = @(Registered)
    $versions = @($codes | ForEach-Object { ProductInfo $_ 'VersionString' }) -join ', '
    Check ($versions -eq "$($to.Version)") "one registration remains, at $($to.Version): $versions"
    $afterUpgrade = SettledAppData
    Check ($afterUpgrade -eq $beforeUpgrade) "every file under $appData is byte-identical to before the upgrade, once the copy it started has settled (G31, F6, G28)"
    if ($afterUpgrade -ne $beforeUpgrade) {
        Compare-Object ($beforeUpgrade -split "`n") ($afterUpgrade -split "`n") | ForEach-Object { Write-Host "     $($_.SideIndicator) $($_.InputObject)" }
    }
    Check ((StoredRunValue) -eq $runValue) 'the Run value is unchanged (F1)'

    # G3, G2: quit, then started again by hand, the first run over, it shows the window as a tray click would, above the
    # tray.
    StopCopies
    $copy = StartFromShortcut
    Check ($null -ne $copy) 'the shortcut started the upgraded copy'
    if ($null -eq $copy) { throw 'nothing further can be checked without the installed copy running' }
    Check (WaitFor { [StashWindows]::Showing($copy.Id) -eq 'flyout' } 5000) "launched by hand, it shows the stash window above the tray as a tray click would, and no other (G3, F4): '$([StashWindows]::Showing($copy.Id))'"

    # G3, G1, G31, G28: started as Windows starts it at sign-in, nothing shows until the tray's click lists the item.
    StopCopies
    $copy = StartAsSignIn
    Check ($null -ne $copy) 'started as at sign-in, the upgraded copy runs'
    if ($null -eq $copy) { throw 'nothing further can be checked without the installed copy running' }
    Check (-not (WaitFor { [StashWindows]::Showing($copy.Id) -ne '' } 3000)) "for three seconds after that start it shows no window: the first run is over (G2, G3): '$([StashWindows]::Showing($copy.Id))'"
    $took = SummonByTray $copy
    Check (($took -ge 0) -and ($took -le 1000)) "a tray click shows its window within a second (G1): $took ms"
    Check (WaitFor { (Elements $copy '1 item' ([Windows.Automation.ControlType]::Text)).Count -eq 1 } 10000) 'the window lists the one item (G31, G28)'
    Check ((@(Get-ChildItem -LiteralPath $stash -Filter '*.png' -File).Count -eq 1) -and ((HashOf $items[0].FullName) -eq $itemBytes)) "the item's file is still in the stash root with its bytes: $($items[0].Name)"

    # N8: a repair puts a deleted file back.
    StopCopies
    $dll = Join-Path $installDir 'ImageStash.dll'
    Remove-Item -LiteralPath $dll
    $exit = Msiexec "/fa `"$($to.Msi)`" /qn /norestart /l*v `"$(Join-Path $work 'repair.log')`""
    Check (($exit -eq 0) -and (Test-Path -LiteralPath $dll) -and ((HashOf $dll) -eq (HashOf (Join-Path $to.Published 'ImageStash.dll')))) "with ImageStash.dll deleted, msiexec /fa /qn /norestart exited 0 and put it back with its SHA-256 (N8): $exit"
    $copy = OneCopy
    Check ($null -ne $copy) "the repair started one copy of $installedExe again (G3)"
    Check (($null -ne $copy) -and (WaitFor { [StashWindows]::Showing($copy.Id) -eq 'flyout' } 10000)) "before this script clicks anything, that copy shows the stash window above the tray, a launch by hand (G3)"

    # The agreement's downgrade refusal: the older MSI over the newer is refused by name and changes nothing.
    $log = Join-Path $work 'downgrade.log'
    $exit = Msiexec "/i `"$($from.Msi)`" /qn /norestart /l*v `"$log`""
    Check ($exit -ne 0) "msiexec /i $(Split-Path $from.Msi -Leaf) over $($to.Version) exited nonzero: $exit"
    Check (Select-String -LiteralPath $log -SimpleMatch 'A newer version of ImageStash is already installed.' -Quiet) 'its log names the refusal: A newer version of ImageStash is already installed. (F10)'
    Check ((Tree $installDir) -eq $to.Files) "$installDir is unchanged, file for file"
    $versions = @(Registered | ForEach-Object { ProductInfo $_ 'VersionString' }) -join ', '
    Check ($versions -eq "$($to.Version)") "the one registration is still at $($to.Version): $versions"

    # F1, N8, F6, G29: the uninstall over a running copy removes what the MSI installed and nothing of the person's. A
    # stash moved into the install folder (E2) is removed by none of G29's routes, so it and a stray file survive, and
    # the folder stays holding only them.
    Check (($null -ne $copy) -and ((SummonByTray $copy) -ge 0)) 'the copy the repair started still runs, and a tray click shows its window'
    $persons = Join-Path $work 'kept by the person'
    New-Item -ItemType Directory -Path (Join-Path $persons 'stash\originals') | Out-Null
    Set-Content -LiteralPath (Join-Path $persons 'stash\stash.db') -Value 'a stash moved here'
    Set-Content -LiteralPath (Join-Path $persons 'stash\originals\picture.png') -Value 'an original'
    Set-Content -LiteralPath (Join-Path $persons 'left by the person.txt') -Value 'a stray file'
    $personsTree = Tree $persons
    Copy-Item -Path (Join-Path $persons '*') -Destination $installDir -Recurse
    $beforeUninstall = SettledAppData
    $runBeforeUninstall = StoredRunValue
    $log = Join-Path $work 'uninstall.log'
    $exit = Msiexec "/x `"$($to.Msi)`" /qn /norestart /l*v `"$log`""
    Check ($exit -eq 0) "msiexec /x $(Split-Path $to.Msi -Leaf) /qn /norestart over the running copy exited 0, not 3010 (F1, N8): $exit"
    Check (CloseStepBeforeFiles $log) 'its log completes close-and-wait before its first file operation (G3, E3)'
    Check (-not (WaitFor { (AnyCopies).Count -gt 0 } 5000)) 'no ImageStash.Windows process remains, and for five seconds none starts: the uninstall starts nothing (G3)'
    Check (StartSkipped $log) 'its log skips the start step, its condition false (G3)'
    $left = Tree $installDir
    Check ($left -eq $personsTree) "$installDir holds exactly what the person kept there, byte for byte: the stash\stash.db moved there and a stray file (G29, E2)"
    $installedLeft = @(Get-ChildItem -LiteralPath $to.Published -Force | Where-Object { Test-Path -LiteralPath (Join-Path $installDir $_.Name) })
    Check ($installedLeft.Count -eq 0) "none of the installed files remains in $installDir (F1, N8): $($installedLeft.Name | Select-Object -First 3)"
    Check (-not (Test-Path -LiteralPath $shortcut)) 'the Start Menu shortcut is gone'
    Check ((Registered).Count -eq 0) 'no registration remains, so Apps lists no ImageStash'
    Check (-not (Test-Path -LiteralPath $appKey)) "$appKey is gone"
    $afterUninstall = Tree $appData
    Check ($afterUninstall -eq $beforeUninstall) "every file under $appData is byte-identical to before the uninstall (F6)"
    if ($afterUninstall -ne $beforeUninstall) {
        Compare-Object ($beforeUninstall -split "`n") ($afterUninstall -split "`n") | ForEach-Object { Write-Host "     $($_.SideIndicator) $($_.InputObject)" }
    }
    Check ((StoredRunValue) -eq $runBeforeUninstall) 'the Run value is as it was before the uninstall: ImageStash owns it (F1)'

    # F1, N8: with nothing of the person's in it, the uninstall removes the install folder whole.
    if (Test-Path -LiteralPath $installDir) { Remove-Item -LiteralPath $installDir -Recurse -Force }
    $exit = Msiexec "/i `"$($to.Msi)`" /qn /norestart /l*v `"$(Join-Path $work 'reinstall.log')`""
    Check (($exit -eq 0) -and ((Tree $installDir) -eq $to.Files)) "with the person's things taken out, msiexec /i $(Split-Path $to.Msi -Leaf) installed the published files again: $exit"
    Check ($null -ne (OneCopy)) "that install started one copy of $installedExe (G3)"
    $null = SettledAppData
    $log = Join-Path $work 'uninstall-empty.log'
    $exit = Msiexec "/x `"$($to.Msi)`" /qn /norestart /l*v `"$log`""
    Check ($exit -eq 0) "msiexec /x $(Split-Path $to.Msi -Leaf) /qn /norestart exited 0: $exit"
    Check ((StartSkipped $log) -and (-not (WaitFor { (AnyCopies).Count -gt 0 } 5000))) 'its log skips the start step, and for five seconds no ImageStash.Windows process runs (G3)'
    Check (-not (Test-Path -LiteralPath $installDir)) "$installDir, holding nothing but what the MSI installed, is gone whole (F1, N8)"
    Check ((-not (Test-Path -LiteralPath $shortcut)) -and ((Registered).Count -eq 0) -and (-not (Test-Path -LiteralPath $appKey))) "the shortcut, the registration and $appKey are gone"
    Check ((Tree $appData) -eq $afterUninstall) "every file under $appData is still byte-identical (F6)"
}
catch {
    Write-Host "FAIL the installer check stopped: $($_.Exception.Message)"
    $failed++
}
finally {
    Write-Host 'cleanup:'
    StopCopies
    foreach ($code in @(Registered | Where-Object { $ours -contains $_ })) {
        $exit = Msiexec "/x $code /qn /norestart"
        Write-Host "  uninstalled $code, which the check installed: exit $exit"
    }
    foreach ($path in $installDir, $shortcut, $appKey) {
        if (Test-Path -LiteralPath $path) {
            Remove-Item -LiteralPath $path -Recurse -Force
            Write-Host "  removed $path, which the check made"
        }
    }
    if (Test-Path -LiteralPath $appData) {
        Remove-Item -LiteralPath $appData -Recurse -Force
        Write-Host "  removed $appData, which the copy made"
    }
    # The copy wrote this value; put back what was there before the check.
    if ((StoredRunValue) -ne $runFound) {
        if ($runFound) {
            $kind, $data = $runFound -split '\|', 2
            New-ItemProperty -Path $runKey -Name ImageStash -PropertyType $kind -Value $data -Force | Out-Null
            Write-Host '  restored the Run value ImageStash the check found'
        }
        else {
            Remove-ItemProperty -Path $runKey -Name ImageStash
            Write-Host '  removed the Run value ImageStash the copy wrote'
        }
    }
    if ($failed -eq 0) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
    else {
        Write-Host "  kept Windows Installer's logs in $work"
    }
}
if ($failed -gt 0) { Write-Host "$failed check(s) failed." } else { Write-Host 'Every check held.' }
exit $failed
