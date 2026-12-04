<#
.SYNOPSIS
Checks the published folder the way a user meets it: publishes into %TEMP%, copies the folder elsewhere, runs the
copy, launches it a second time, launches it by hand and starts it as Windows does at sign-in once the first has ended,
summons its window over a stash of 5,000 pictures that the focused check builds, then
has check-published-paste.ps1 drive the paste moment into a window of its own (the tray's posted click and Enter, the
real Ctrl+Alt+Space and Enter, a target closed before Enter, a shortcut another program holds) and
check-published-paste-in.ps1 paste a copied picture into the stash with the real Ctrl+V, then has
check-published-screenshot.ps1 start Take a screenshot by each of its three ways in and cancel it, and
check-published-capture.ps1 start Record a clip from the tray and the + menu and cancel it, then stash the clipboard's
image, take a screenshot, select waiting regions, start two clips by tray and shortcut, then cancel a third region
while waiting (G15, G34, F5, F12, F4, G3, E3), and check-published-editor.ps1 caption a screenshot through its card's
Edit and trim a recording through its card's Trim, each saved and read back (G16, G20, G21, G22, G26), and
check-published-open-with.ps1 open the shell's Open-with dialog from the item menu and the preview's More options menu,
write over the copies as another program would, and read back each adoption, its Undo, its expiry and an undecodable
rewrite refused (G27, G2, G19, G29, G35), and check-published-settings.ps1 open the Settings page from the tray, have
its shortcut fields refuse a combination another program holds, one that types a character and Ctrl+V, remap the
screenshot shortcut, open it again on a shortcut another program took, switch Start with Windows off and on, set Theme
and open the stash folder through Open folder (G32, G33, G34, F1, F5, F10, G35), and check-published-move.ps1 have
Move... refuse a folder that is not empty, the Open with... folder and the stash itself, then carry the stash three
times, waiting for a recording, a Delete's Undo and an edit and refusing a capture and a paste meanwhile, and open it
at its new place after a restart (G30, G32, G35, R9, E2), and, last, check-published-earlier-build.ps1 publish the
commit -EarlierCommit names, have that build fill a stash and save settings, and open them with the copy (G31, F11),
and cleans up everything it made. Exits 0 when every check held.

Runs against the signed-in user's real %LOCALAPPDATA%\ImageStash, Run key, clipboard and Recycle Bin; it refuses to
start while ImageStash runs, and puts back what it found there, except the clipboard, which keeps the copy. While that
folder exists it skips the first-run checks, the stash folder that cannot be created, the 5,000-picture stash, and the
paste phases, captures, edits and adoptions that would record a use in the user's stash, add an item to it or replace
an item's picture, the Settings phase, which would change the user's settings, and the Move and earlier-build phases,
which would move or replace the user's stash, printing a line beginning "skipped:" for each, and still exits 0 when
every check it ran held. Without -EarlierCommit, a commit this repository holds whose store is at a lower version than
this build's (any from before store version 6), the earlier-build phase is skipped too. Pass -EarlierCaption with
an editor-capable commit to save a caption there and find and paste it after the upgrade.

.EXAMPLE
powershell.exe -NoProfile -File tools/check-published.ps1
#>
param([string] $EarlierCommit = '', [switch] $EarlierCaption)
$ErrorActionPreference = 'Stop'
if ($EarlierCaption -and -not $EarlierCommit) { throw '-EarlierCaption needs -EarlierCommit with an editor-capable build' }

$work = Join-Path $env:TEMP ('ImageStash-published-check-' + [guid]::NewGuid().ToString('N'))
$publish = Join-Path $work 'publish'
$copy = Join-Path $work 'copy'
$exe = Join-Path $copy 'ImageStash.Windows.exe'
$appData = Join-Path $env:LOCALAPPDATA 'ImageStash'
$settingsFile = Join-Path $appData 'settings.json'
$stash = Join-Path $appData 'stash'
$storeFile = Join-Path $stash 'stash.db'
$openWithMarker = Join-Path $appData 'open-with\README.txt'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$failures = New-Object System.Collections.Generic.List[string]

. (Join-Path $PSScriptRoot 'stash-windows.ps1')

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// What the check reads back after the copy: the clipboard's formats as a paste finds them, and the store's rows through
// the SQLite Windows itself carries (winsqlite3.dll), opened read-only.
public static class CopyReadBack
{
    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFileW(IntPtr drop, uint index, StringBuilder file, uint length);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_open_v2")] private static extern int Open(byte[] path, out IntPtr db, int flags, IntPtr vfs);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_busy_timeout")] private static extern int BusyTimeout(IntPtr db, int ms);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_prepare_v2")] private static extern int Prepare(IntPtr db, byte[] sql, int length, out IntPtr statement, IntPtr tail);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_step")] private static extern int Step(IntPtr statement);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_text")] private static extern IntPtr ColumnText(IntPtr statement, int column);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_bytes")] private static extern int ColumnBytes(IntPtr statement, int column);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_finalize")] private static extern int Finalize(IntPtr statement);
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_close")] private static extern int Close(IntPtr db);

    /// <summary>"files=a|b png=True dibv5=True effect=1", or "unopened" when the clipboard stayed held.</summary>
    public static string Clipboard()
    {
        for (var attempt = 0; !OpenClipboard(IntPtr.Zero); attempt++)
        {
            if (attempt == 40) { return "unopened"; }
            Thread.Sleep(50);
        }
        try
        {
            var files = new List<string>();
            var drop = GetClipboardData(15);
            if (drop != IntPtr.Zero)
            {
                var count = DragQueryFileW(drop, 0xFFFFFFFF, null, 0);
                for (uint i = 0; i < count; i++)
                {
                    var name = new StringBuilder(1024);
                    DragQueryFileW(drop, i, name, (uint)name.Capacity);
                    files.Add(name.ToString());
                }
            }
            var effect = -1;
            var memory = GetClipboardData(RegisterClipboardFormatW("Preferred DropEffect"));
            if (memory != IntPtr.Zero)
            {
                effect = Marshal.ReadInt32(GlobalLock(memory));
                GlobalUnlock(memory);
            }
            return string.Format("files={0} png={1} dibv5={2} effect={3}", string.Join("|", files),
                IsClipboardFormatAvailable(RegisterClipboardFormatW("PNG")), IsClipboardFormatAvailable(17), effect);
        }
        finally { CloseClipboard(); }
    }

    /// <summary>The first column of the first row <paramref name="sql"/> returns from the store, as text; null for no row.</summary>
    public static string Query(string store, string sql)
    {
        IntPtr db;
        // SQLITE_OPEN_READONLY; a store write in progress is waited for, as SQLite waits.
        if (Open(Encoding.UTF8.GetBytes(store + "\0"), out db, 1, IntPtr.Zero) != 0) { Close(db); throw new InvalidOperationException("the store did not open"); }
        try
        {
            BusyTimeout(db, 2000);
            IntPtr statement;
            if (Prepare(db, Encoding.UTF8.GetBytes(sql + "\0"), -1, out statement, IntPtr.Zero) != 0) { throw new InvalidOperationException("the query did not prepare: " + sql); }
            try
            {
                var stepped = Step(statement);
                if (stepped == 101) { return null; }
                if (stepped != 100) { throw new InvalidOperationException("the query failed with " + stepped + ": " + sql); }
                var bytes = new byte[ColumnBytes(statement, 0)];
                Marshal.Copy(ColumnText(statement, 0), bytes, 0, bytes.Length);
                return Encoding.UTF8.GetString(bytes);
            }
            finally { Finalize(statement); }
        }
        finally { Close(db); }
    }
}
'@

function Check([bool] $held, [string] $what) {
    if ($held) { Write-Host "ok   $what" } else { Write-Host "FAIL $what"; $failures.Add($what) }
}

function RunValue {
    $entry = Get-ItemProperty -Path $runKey -Name ImageStash -ErrorAction SilentlyContinue
    if ($entry) { $entry.ImageStash } else { $null }
}

# The Run value as stored: its registry type and its data with environment variables left unexpanded.
function StoredRunValue {
    $key = Get-Item -Path $runKey
    if ($key.GetValueNames() -notcontains 'ImageStash') { return $null }
    @{ Kind = $key.GetValueKind('ImageStash'); Data = $key.GetValue('ImageStash', $null, 'DoNotExpandEnvironmentNames') }
}

function CopyProcesses {
    @(Get-Process -Name ImageStash.Windows -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })
}

function WaitFor([scriptblock] $condition, [int] $seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        if (& $condition) { return $true }
        Start-Sleep -Milliseconds 200
    }
    return [bool](& $condition)
}

# The store's header without SQLite (sqlite.org/fileformat.html, 1.3): byte 18 is 1 for a rollback journal and 2 for
# WAL; bytes 60 to 63 are the user version, big-endian. Read sharing what the running store holds open.
function StoreHeader {
    if (-not (Test-Path $storeFile)) { return $null }
    $stream = [IO.FileStream]::new($storeFile, 'Open', 'Read', 'ReadWrite, Delete')
    try {
        $header = New-Object byte[] 64
        if ($stream.Read($header, 0, 64) -lt 64) { return $null }
        $header
    }
    finally { $stream.Dispose() }
}

# The version a store this build creates carries: StoreSchema.CurrentVersion.
$storeVersion = 6

# A rollback-journal commit is complete only once its journal is deleted, after the header already reads the new version.
function StoreAtCurrentVersion {
    $header = StoreHeader
    ($null -ne $header) -and ($header[18] -eq 1) -and ($header[60] -eq 0) -and ($header[61] -eq 0) -and ($header[62] -eq 0) -and ($header[63] -eq $storeVersion) -and
        -not (Test-Path ($storeFile + '-journal'))
}

function Snapshot {
    Get-ChildItem -Path $appData -Recurse -Force | Sort-Object FullName |
        ForEach-Object { '{0}|{1}|{2}' -f $_.FullName, $_.LastWriteTimeUtc.Ticks, $_.Length } | Out-String
}

if (Get-Process -Name ImageStash.Windows -ErrorAction SilentlyContinue) {
    Write-Host 'ImageStash is running; quit it from its tray menu, then run this check again.'
    exit 1
}

$createdAppData = -not (Test-Path $appData)
$foundInAppData = @()
if (-not $createdAppData) {
    $foundInAppData = @(Get-ChildItem -Path $appData -Recurse -Force | ForEach-Object { $_.FullName })
}
$runBefore = StoredRunValue

# What start must do with the Run value: the default turns it on; a user's existing settings may turn it off, and
# settings that cannot be read leave it alone, so nothing about it is checked then.
$expectRun = $true
if (Test-Path $settingsFile) {
    try {
        $expectRun = (Get-Content -Raw -Path $settingsFile | ConvertFrom-Json).startWithWindows -ne $false
    }
    catch {
        $expectRun = $null
    }
}

function RunAsExpected {
    if ($null -eq $expectRun) { return $true }
    if ($expectRun) { return (RunValue) -eq $expectedRun }
    return $null -eq (RunValue)
}

try {
    & (Join-Path $PSScriptRoot 'publish.ps1') -Output $publish | Out-Host
    Write-Host "publish folder: $publish"
    Check (Test-Path (Join-Path $publish 'ImageStash.Windows.exe')) 'the folder holds ImageStash.Windows.exe'
    Check (Test-Path (Join-Path $publish 'coreclr.dll')) 'the folder holds the .NET runtime (coreclr.dll), so it is self-contained'

    Copy-Item -Path $publish -Destination $copy -Recurse
    $first = Start-Process -FilePath $exe -PassThru
    Write-Host "launched a copy of the folder: $exe"
    $expectedRun = [StashWindows]::RunData($exe)
    $settled = WaitFor { (Test-Path $settingsFile) -and (RunAsExpected) } 20
    if ($null -eq $expectRun) {
        Write-Host "skipped: $settingsFile could not be read, so ImageStash leaves the Run value as it is"
    }
    elseif ($expectRun) {
        Check $settled "the Run value ImageStash names the copy's executable, then the argument that marks the start at sign-in (F1, G3, S8): $(RunValue)"
    }
    else {
        Check $settled 'the Run value ImageStash is absent, as the existing settings turn Start with Windows off'
    }
    Start-Sleep -Seconds 1
    Check (-not $first.HasExited) 'the first launch keeps running'
    if ($createdAppData) {
        Check (WaitFor { [StashWindows]::Showing($first.Id) -eq 'pinned' } 20) "on a first run with an empty stash the first launch shows one window, the stash window pinned with a title bar, and no other (G2, F4): '$([StashWindows]::Showing($first.Id))'"
    }
    else {
        Write-Host "skipped: folder existed ($appData), so whether this is a first run is the user's; showing: '$([StashWindows]::Showing($first.Id))'"
    }

    if ($createdAppData) {
        $settings = Get-Content -Raw -Path $settingsFile | ConvertFrom-Json
        $defaults = ($settings.version -eq 1) -and
            ($settings.shortcuts.open -eq 'Ctrl+Alt+Space') -and ($settings.shortcuts.screenshot -eq 'Ctrl+PrtScn') -and
            ($settings.shortcuts.record -eq 'Ctrl+Shift+PrtScn') -and ($settings.shortcuts.stashClipboardImage -eq 'Win+Alt+V') -and
            ($settings.alsoCopyCapture -eq $true) -and ($settings.recordingMaxSeconds -eq 30) -and ($settings.recordPointer -eq $true) -and
            ($null -eq $settings.stashFolder) -and ($settings.startWithWindows -eq $true) -and ($settings.theme -eq 'system')
        Check $defaults "$settingsFile holds G32's defaults"
    }
    else {
        Write-Host "skipped: folder existed ($appData), so its settings are the user's, not the defaults"
    }

    if ($createdAppData) {
        Check (WaitFor { StoreAtCurrentVersion } 20) "$storeFile exists as a rollback-journal store (header byte 18 is 1) at user version $storeVersion (bytes 60 to 63), its first commit complete"
        Check ((Test-Path (Join-Path $stash 'originals') -PathType Container) -and (Test-Path (Join-Path $stash '.work') -PathType Container)) "$stash holds originals\ and .work\"
        Check (@(Get-ChildItem -Path (Join-Path $stash '.work') -Force -ErrorAction SilentlyContinue).Count -eq 0) "$stash\.work\ is empty"
    }
    else {
        Write-Host "skipped: folder existed ($appData), so the stash there is the user's"
    }
    # Every start makes the Open with folder and its marker where missing, so the folder is never empty (G30, R8).
    Check (WaitFor { Test-Path $openWithMarker -PathType Leaf } 20) "the start made $openWithMarker"

    # The file system refreshes a folder's listed times lazily after the first launch's own writes, so the comparison
    # starts from a listing that has stopped changing.
    $before = Snapshot
    $deadline = (Get-Date).AddSeconds(10)
    do {
        Start-Sleep -Milliseconds 500
        $previous = $before
        $before = Snapshot
    } while (($before -ne $previous) -and ((Get-Date) -lt $deadline))
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $second = Start-Process -FilePath $exe -PassThru
    $null = $second.Handle
    $exited = $second.WaitForExit(5000)
    Check ($exited -and $second.ExitCode -eq 0) ("a second launch exited with 0 within five seconds (after {0} ms)" -f $clock.ElapsedMilliseconds)
    Check ((CopyProcesses).Count -eq 1) 'one ImageStash.Windows process remained'
    $expectPinned = $createdAppData
    if (-not $createdAppData) {
        try { $expectPinned = (Get-Content -Raw -Path $settingsFile | ConvertFrom-Json).pinned -eq $true } catch { $expectPinned = $false }
    }
    $expectShown = if ($expectPinned) { 'pinned' } else { 'flyout' }
    Check (WaitFor { [StashWindows]::Showing($first.Id) -eq $expectShown } 5) "the second launch had the running instance show its window as a tray click would, the $expectShown one, and no other (G3, F4): '$([StashWindows]::Showing($first.Id))'"
    $after = Snapshot
    Check ($after -eq $before) "the second launch changed no file under $appData"
    if ($after -ne $before) {
        Compare-Object ($before -split "`r?`n") ($after -split "`r?`n") | ForEach-Object { Write-Host "     $($_.SideIndicator) $($_.InputObject)" }
    }

    Stop-Process -Id $first.Id -Force
    $first.WaitForExit()
    Remove-ItemProperty -Path $runKey -Name ImageStash -ErrorAction SilentlyContinue
    if ($createdAppData) { Remove-Item -Path $openWithMarker -Force }
    $fresh = Start-Process -FilePath $exe -PassThru
    if ($expectRun) {
        Check (WaitFor { (RunValue) -eq $expectedRun } 20) 'after the first ended, a fresh launch runs and writes the Run value again at its start'
    }
    else {
        Start-Sleep -Seconds 3
    }
    Check (-not $fresh.HasExited) 'after the first ended, a fresh launch keeps running'
    Check (WaitFor { Test-Path $openWithMarker -PathType Leaf } 20) "after the first ended, the fresh launch made $openWithMarker again at its start"
    # Settings from an earlier run, so no first run: a launch by hand reopens pinned when the previous run ended pinned
    # (as the first run did) and otherwise shows the flyout above the tray; a start at sign-in shows none (G2, G3).
    if ($createdAppData) {
        $savedPinned = (Get-Content -Raw -Path $settingsFile | ConvertFrom-Json).pinned -eq $true
        Check $savedPinned "the first run's pinned state was persisted to $settingsFile (G2, G3)"
    }
    $expectFresh = if ($expectPinned) { 'pinned' } else { 'flyout' }
    Check (WaitFor { [StashWindows]::Showing($fresh.Id) -eq $expectFresh } 5) "the fresh launch by hand shows the stash window ($expectFresh), and no other (G2, G3, F4): '$([StashWindows]::Showing($fresh.Id))'"
    Stop-Process -Id $fresh.Id -Force
    $fresh.WaitForExit()
    $signedIn = Start-Process -FilePath $exe -ArgumentList ([StashWindows]::SignInArgument) -PassThru
    Start-Sleep -Seconds 3
    Check ((-not $signedIn.HasExited) -and ([StashWindows]::Showing($signedIn.Id) -eq '')) "started as Windows starts it at sign-in, it keeps running and shows no window (G3): '$([StashWindows]::Showing($signedIn.Id))'"
    $running = $signedIn
    $pasteStore = ''

    if ($createdAppData) {
        # A stash folder that cannot be created: start names it in the tray tooltip and keeps running with Quit (G35).
        Stop-Process -Id $signedIn.Id -Force
        $signedIn.WaitForExit()
        $blocker = Join-Path $appData 'blocker'
        Set-Content -Path $blocker -Value 'a file where a folder should be'
        $settings = Get-Content -Raw -Path $settingsFile | ConvertFrom-Json
        $settings.stashFolder = Join-Path $blocker 'stash'
        $settings.pinned = $false
        $settings | ConvertTo-Json -Depth 5 | Set-Content -Path $settingsFile -Encoding UTF8
        # Gone, so a start that ignored the setting and opened the default location would show by recreating it.
        Remove-Item -Path $stash -Recurse -Force
        $blocked = Start-Process -FilePath $exe -PassThru
        Start-Sleep -Seconds 3
        Check (-not $blocked.HasExited) 'with a stash folder that cannot be created, ImageStash keeps running'
        Check ([StashWindows]::Showing($blocked.Id) -eq 'flyout') "launched by hand, it still shows the window above the tray as a tray click would, though the stash did not open (G3): '$([StashWindows]::Showing($blocked.Id))'"
        Check ((Get-Item $blocker) -is [IO.FileInfo]) 'the file in the way of the stash folder is left as it was'
        Check (-not (Test-Path $stash)) 'it opened no stash at the default location instead'

        # E4 with G1: 5,000 pictures in the stash the focused check builds and leaves here when asked; settings from
        # an earlier run and a start as Windows makes it at sign-in, so it shows no window; then the tray icon's click
        # shows it within the second.
        Stop-Process -Id $blocked.Id -Force
        $blocked.WaitForExit()
        Remove-Item -Path $blocker -Force
        $large = Join-Path $work 'stash-of-5000'
        $env:IMAGESTASH_FIVE_THOUSAND_STASH = $large
        try {
            & dotnet test (Join-Path (Split-Path $PSScriptRoot -Parent) 'tests\ImageStash.Tests') --filter 'FullyQualifiedName~FiveThousandPictures' | Out-Host
        }
        finally {
            Remove-Item -Path Env:\IMAGESTASH_FIVE_THOUSAND_STASH
        }
        Check (Test-Path (Join-Path $large 'stash.db')) "the 5,000-picture check left its stash at $large"
        $settings = Get-Content -Raw -Path $settingsFile | ConvertFrom-Json
        $settings.stashFolder = $large
        $settings | ConvertTo-Json -Depth 5 | Set-Content -Path $settingsFile -Encoding UTF8
        $big = Start-Process -FilePath $exe -ArgumentList ([StashWindows]::SignInArgument) -PassThru
        # The stash opens at start, before a summon reads it (State: Every change); 5,000 rows take a moment.
        Start-Sleep -Seconds 3
        Check ((-not $big.HasExited) -and ([StashWindows]::Showing($big.Id) -eq '')) 'over 5,000 pictures, with settings from an earlier run, a start as Windows makes it at sign-in shows no window (G3)'
        $running = $big
        $pasteStore = Join-Path $large 'stash.db'
    }
    else {
        Write-Host "skipped: folder existed ($appData), so a stash folder that cannot be created and the 5,000-picture stash are not tried"
    }

    if (-not $createdAppData -and $expectPinned) {
        Write-Host "skipped: the user's settings remember pinned mode ($settingsFile), so the flyout-mode paste, screenshot and capture phases do not run"
    }
    else {
        # G1, G8, G10, G16, G33 and N3 on the running copy: over the check's own 5,000 pictures, or over the user's stash
        # without the phases that record a use. Its lines are printed as it goes; its exit counts what failed.
        & (Join-Path $PSScriptRoot 'check-published-paste.ps1') -Exe $exe -Running $running.Id -Store $pasteStore -Work $work
        Check ($LASTEXITCODE -eq 0) "the paste phases held: $LASTEXITCODE of them failed"

        # G13, G12, F12, G7 on the running copy: a copied picture pasted into the check's own 5,000 pictures with the real
        # Ctrl+V; over the user's stash it is skipped, since it adds an item there.
        & (Join-Path $PSScriptRoot 'check-published-paste-in.ps1') -Exe $exe -Store $pasteStore
        Check ($LASTEXITCODE -eq 0) "the paste-in phase held: $LASTEXITCODE of its checks failed"

        # F5, G14, G34, G2, G3 on the running copy: Take a screenshot from the real Ctrl+PrtScn, the tray menu and the
        # flyout's + menu, each capture cancelled, so it adds nothing and runs over the user's stash too.
        & (Join-Path $PSScriptRoot 'check-published-screenshot.ps1') -Exe $exe -Store $pasteStore
        Check ($LASTEXITCODE -eq 0) "the screenshot phase held: $LASTEXITCODE of its checks failed"

        # F5, G13, G14, G15, G16, G34, G2, G3, F4 on the running copy: Record a clip's tray and + menu entries, cancelled;
        # over the check's own stash, the three captures from their real shortcuts, saved; over the user's it is skipped.
        & (Join-Path $PSScriptRoot 'check-published-capture.ps1') -Exe $exe -Store $pasteStore
        Check ($LASTEXITCODE -eq 0) "the capture phase held: $LASTEXITCODE of its checks failed"
    }

    # G16, G20, G21, G22, G26, F3 on the running copy: a screenshot captioned through its card's Edit and a recording
    # trimmed through its card's Trim, saved and read back; over the user's stash it is skipped, since it adds items there.
    & (Join-Path $PSScriptRoot 'check-published-editor.ps1') -Exe $exe -Store $pasteStore
    Check ($LASTEXITCODE -eq 0) "the editor phase held: $LASTEXITCODE of its checks failed"

    # G27, G2, G19, G29, G35, R9 on the running copy: Open with... on an unedited still and on the editor phase's edited
    # item, a script writing over the copies; over the user's stash it is skipped, since it replaces items' pictures there.
    & (Join-Path $PSScriptRoot 'check-published-open-with.ps1') -Exe $exe -Store $pasteStore
    Check ($LASTEXITCODE -eq 0) "the Open with... phase held: $LASTEXITCODE of its checks failed"

    # G32, G33, G34, F1, F5, F10, G35 on the running copy: the Settings page from the tray, its shortcut fields refusing
    # and remapping, Start with Windows, Theme and Open folder; over the user's settings it is skipped, since it changes them.
    & (Join-Path $PSScriptRoot 'check-published-settings.ps1') -Exe $exe -Store $pasteStore
    Check ($LASTEXITCODE -eq 0) "the Settings phase held: $LASTEXITCODE of its checks failed"

    # G30, G32, G35, R9, G16, G18, G20, E2 on the running copy: Move... refused three folders, then carrying the stash
    # three times, past a recording, a Delete's Undo and an edit; over the user's stash it is skipped, since it moves it.
    & (Join-Path $PSScriptRoot 'check-published-move.ps1') -Exe $exe -Store $pasteStore -Work $work
    Check ($LASTEXITCODE -eq 0) "the Move phase held: $LASTEXITCODE of its checks failed"

    # G31, F11, Done when 4, last: the copy stopped, an earlier build fills a stash and saves settings, and the copy
    # opens them; over the user's stash and settings it is skipped, since it replaces them.
    & (Join-Path $PSScriptRoot 'check-published-earlier-build.ps1') -Exe $exe -Store $pasteStore -Work $work -EarlierCommit $EarlierCommit -EarlierCaption:$EarlierCaption
    Check ($LASTEXITCODE -eq 0) "the earlier-build phase held: $LASTEXITCODE of its checks failed"
}
finally {
    Write-Host 'cleanup:'
    foreach ($process in CopyProcesses) {
        Stop-Process -Id $process.Id -Force
        $process.WaitForExit()
        Write-Host "  stopped process $($process.Id)"
    }
    # The product wrote this entry for the copy; put back what was there before the check.
    if ($null -ne $runBefore) {
        New-ItemProperty -Path $runKey -Name ImageStash -PropertyType $runBefore.Kind -Value $runBefore.Data -Force | Out-Null
        Write-Host '  restored the Run value ImageStash the check found'
    }
    elseif ($null -ne (RunValue)) {
        Remove-ItemProperty -Path $runKey -Name ImageStash
        Write-Host '  removed the Run value ImageStash the product wrote'
    }
    if (Test-Path $work) {
        Remove-Item -Path $work -Recurse -Force
        Write-Host "  removed the copy and the publish folder ($work)"
    }
    if ($createdAppData -and (Test-Path $appData)) {
        Remove-Item -Path $appData -Recurse -Force
        Write-Host "  removed $appData, which the check created"
    }
    elseif (-not $createdAppData) {
        # Deepest first, so a folder the check created is empty of what the check made before it goes.
        $made = @(Get-ChildItem -Path $appData -Recurse -Force | Where-Object { $foundInAppData -notcontains $_.FullName } |
            Sort-Object { $_.FullName.Length } -Descending)
        foreach ($item in $made) {
            Remove-Item -LiteralPath $item.FullName -Recurse -Force
            Write-Host "  removed $($item.FullName), which the check created"
        }
    }
}

Write-Host ''
Write-Host 'A person observes, with a published copy running:'
Write-Host "  1. the ImageStash icon is in the notification area, among the hidden icons as a new icon is; pointing at it reads ""ImageStash $([char]0xB7) Ctrl+Alt+Space"","
Write-Host "     and ""ImageStash $([char]0xB7) shortcuts paused"" while Pause shortcuts is checked and no failures are named, the shortcut back when resumed (G33, G34);"
Write-Host '  2. a right-click on it opens a menu holding Open ImageStash beside Ctrl+Alt+Space, then a separator, Take a screenshot beside Ctrl+PrtScn, Record a clip beside Ctrl+Shift+PrtScn, Stash clipboard image beside the Win, Alt and V keys, a separator, Pause shortcuts, Settings, a separator and Quit ImageStash; Quit ImageStash ends the process and removes the icon at once unless an unsaved edit, a running or saving recording, or a running import is in progress, in which case it brings the stash window forward with a notice naming each and offering "Quit anyway" (G3, G34);'
Write-Host '  3. on a first run the window opens pinned with "Your stash is empty" and the line about dropping files, then rows, each with its shortcut in key caps:'
Write-Host '     Paste a copied image Ctrl+V, Take a screenshot Ctrl+PrtScn, Record a clip Ctrl+Shift+PrtScn, Stash the clipboard image Win+Alt+V and Import files'
Write-Host '     Ctrl+O, a click on a row doing it, as its shortcut does, the search box keeping the focus; under them a line saying ImageStash opens from any'
Write-Host '     app with Ctrl+Alt+Space or from its icon in the tray, and that closing this window keeps it running; it takes a drop, on a row too;'
Write-Host '     the look is Paper, Fluent with Segoe UI Variable text and the system''s accent, in the system''s theme, light and dark; a focused'
Write-Host '     field keeps its grey edge all round with its bottom edge in the accent, and a selected tile''s ring stands a little off the tile (G2, F10);'
Write-Host '  4. a left-click on the icon, Open ImageStash, and launching the executable again each show the window above the icon within a'
Write-Host '     second, the search box focused with its text selected, showing what it was left on (Recent at the first show, or All while Recent'
Write-Host '     is empty, with its first item selected); with the pinned window behind another window, Open ImageStash brings it to the front where it'
Write-Host '     is, every time; Close hides it and ImageStash keeps running; after Quit, starting the executable again shows the window the same'
Write-Host '     way, while the start Windows makes at the next sign-in waits in the tray and shows nothing (G1, G3, G34);'
Write-Host '  5. one drop from File Explorer of a JPG, a transparent PNG, an animated GIF, an animated WebP, an MP4 and a link: the card counts four'
Write-Host '     and two before release; four are added once, selected, first in All, and the MP4 and the link are refused by name; the same GIF'
Write-Host '     again is already in the stash; with a tag chip lit, the card says each picture gets its tag, those already in the stash too, the'
Write-Host '     GIF dropped once more gets it, the notice saying the import gave it that tag, and its Undo takes the tag off the GIF again;'
Write-Host '     Undo of a two-file drop leaves the four; a drop of files all already in the stash selects those pictures in All; a drop of a'
Write-Host '     large folder during which you type in the search box (or move the selection, click a chip, or press Space) ends with your search,'
Write-Host '     selection and preview as you left them and the notice offering Show beside Undo, which clears the search and selects the new'
Write-Host '     pictures in All, taking no focus; a JPG renamed photo.jfif, a PNG renamed with no extension and a text file named'
Write-Host '     LICENSE in one drop: the card counts 1 supported file and 2 to check, both pictures are added (Reveal in File Explorer'
Write-Host '     shows photo.jpg and a .png) and LICENSE is skipped as a file without an extension (F3); a picture dragged out of Edge'
Write-Host '     or Chrome is added, and a link dragged from the address bar is refused with nothing fetched: record what each arrived'
Write-Host '     as, and the name each picture came under; with the flyout opened by Ctrl+Alt+Space over the browser, not pinned, an'
Write-Host '     animated GIF dragged out of the page onto it: the flyout stays while the mouse button is held, shows the drop card, and'
Write-Host '     hides once the GIF is dropped; Ctrl+Alt+Space then shows it in All with the GIF first and selected, playing, and the'
Write-Host '     notice with its Undo (G2, G11, G12, N2, N4);'
Write-Host '  6. Ctrl+O and the + menu''s Import files... open the picker, the flyout stays up while it is open, and the chosen files are added (G2, G12);'
Write-Host '  7. the import''s notice lasts as long as its words take to read, six to twenty seconds, longer while hovered, its time stopped while the flyout'
Write-Host '     is hidden; one naming a refused file, as step 5''s does, stays past its time without its Undo until its close button or the next drop (G16);'
Write-Host '  8. the flyout hides when another app takes focus, at once on Alt+Tab, and on a click in another app as the mouse button comes up,'
Write-Host '     not as it goes down; the pinned window stays; Esc clears the search, then hides the flyout; typing'
Write-Host '     searches. Up and Down move the selection from the search box. Left and Right move it too while the box is empty; with text, even'
Write-Host '     a single space or selected text, those keys edit the caret or text selection. Tab reaches the grid. Click a non-leading tag chip:'
Write-Host '     it moves to the front lit and the remaining chips narrow to tags that further filter the matches; click the lit chip at the front'
Write-Host '     to take out its word and restore the unfiltered row.'
Write-Host '     With cat, vacation and joy on the same picture, pick cat then vacation and confirm both words remain. Type cat #jo, pick joy and confirm'
Write-Host '     cat joy and a caret at the end. Type jo followed by a space, pick joy via Every tag and confirm jo joy.'
Write-Host '     Clear the search with pear and plum on separate pictures. Click pear: pear stays lit at the front and plum leaves the row. Even in a wide window,'
Write-Host '     pick plum from the right-edge Every tag, which lists all live tags. Both pear and plum show lit at the front with no pictures matching.'
Write-Host '     Close the picker, click the lit plum chip to remove its word, and confirm pear matches again.'
Write-Host '     The pinned size and place come back, also after a minimise from its title bar'
Write-Host '     and a Quit while minimised, on either display; the pinned window''s top or left edge dragged past its minimum stops there and the window'
Write-Host '     does not move,'
Write-Host '     on either display (G2, G4, G5, G7, G17, G20, G21);'
Write-Host '     Clear the search and drag two tiles, one at a time, onto the same tag chip without moving the drop point. Both get the tag.'
Write-Host '     Take a tag off its last picture: its place dims and takes no clicks or drops. Every tag still lists the live tags by current count.'
Write-Host '     Choose the current scope again or summon the window. The dead place goes and the live chips take the latest order.'
Write-Host '  9. after filtering by a tag and again after clicking that chip off, scroll the grid and move between two similar stills with different tags'
Write-Host '     and favorite flags. Each tile gets an immediate neutral outline, distinct from the selection and focus rings. Wait for the tip beside'
Write-Host '     the tile with its name, up to three tags and a star for a favorite. Copy while hovering another tile and check the clipboard holds the'
Write-Host '     selection. Click or drag the hovered tile while its tip shows. Scroll with the pointer still: the old tip goes, and a new tile gets its'
Write-Host '     own delay. Leaving for a gap, opening the preview or editor, and hiding the window each dismiss the tip. Repeat in the flyout and pinned'
Write-Host '     window in light and dark, including both displays at different scales. The tip stays beside the visible tile within the working area.'
Write-Host '     Span the displays with the pinned window and hover each half of a tile that crosses the seam. The tip stays on the pointer''s display.'
Write-Host '     An animated tile plays while hovered or selected, one at a time, and stops when neither applies; Ctrl+wheel and Ctrl with + or -'
Write-Host '     step the thumbnails through five sizes, the two largest new, the same size after Quit and a new start; with Settings open beside'
Write-Host '     the pinned window, each Thumbnail size chosen there changes the grid at once, and each size Ctrl+wheel reaches shows in that list (G6, G32);'
Write-Host ' 10. over 5,000 pictures, typing in the search answers as the keys are pressed (E4): set IMAGESTASH_FIVE_THOUSAND_STASH to an empty'
Write-Host '     folder, run the focused check FiveThousandPictures, and point settings.json''s stashFolder at that folder;'
Write-Host ' 11. with a stash folder that cannot be created, the icon''s tooltip reads "Couldn''t open the stash ..." and Quit still works;'
Write-Host " 12. from a real click on the tray the footer reads ""Enter $([char]0xB7) Copy""; with the transparent PNG selected, Enter: a paste into an Explorer folder makes a copy of"
Write-Host '     its file, and Paint and Word paste the picture, record whether its transparency shows. The window stays. Choose Recent to see the'
Write-Host '     picture first. A double-click and the item menu''s Copy do the same. The animated GIF, the animated WebP and three selected items paste'
Write-Host '     into a folder as their files (G8, G10, G4);'
Write-Host ' 13. Ctrl+C from the search box and from the grid copies the same, and the window stays (G7, G9);'
Write-Host '     In pinned Recent, scroll down and copy a picture below the first row. The same tiles and selection stay in view at the same scroll offset.'
Write-Host '     Summon the pinned window again. The copied picture is now first and still selected.'
Write-Host ' 14. a tile dragged into an Explorer folder lands there as a copy, the stash file stays, and the flyout stays up until the drop; three'
Write-Host '     selected tiles land as three files; Esc during a drag lands nothing and Recent does not change; a tile dragged into Microsoft'
Write-Host '     Teams'' composer: record what Teams shows (G9, G2, G10);'
Write-Host ' 15. a press on one of three selected tiles, released without moving, selects that tile alone (G17);'
Write-Host ' 16. from a real click on the tray, a right-click on an unselected tile selects it and its menu opens at the pointer, reading Copy (Enter), Preview (Space),'
Write-Host '     Edit (Ctrl+E), Add to Favorites (Ctrl+D), Rename (F2), Add tags... (Ctrl+T), Save a copy..., Open with..., Reveal in File Explorer, Delete (Del),'
Write-Host '     with Add tag after Add tags... while the stash holds a tag, Remove tag after Add tag while the tile carries a tag, and Revert to original and Save as'
Write-Host '     new item in their own group below Reveal in File Explorer on an edited tile; on one of three selected tiles the selection stays and the menu reads'
Write-Host '     Copy 3 items, Add to Favorites, Add tags..., Add tag (while the stash holds a tag, its submenu offering every tag), Delete 3 items; Add tags... opens the tag field over the selected'
Write-Host '     tiles with its suggestions (Tab taking the chosen or first suggestion) and, while nothing is'
Write-Host '     typed, offers every tag on one click, the commonest first, marking the tags every selected item carries, a pick giving the tag to every'
Write-Host '     selected item or taking it off all of them when all carry it, the field following at once; Ctrl+V there with words on the clipboard'
Write-Host '     puts them in the box as typed and Enter adds each as a tag; Esc with that list open closes the list alone, in the preview too, and the'
Write-Host '     next Esc the field or the preview;'
Write-Host '     Delete there and Del in the grid remove the items at once with a notice and its Undo, which brings them back (G8, G17, G18);'
Write-Host ' 17. Save a copy... suggests the item''s file name and format, the flyout stays up while it is open, the dialog asks before replacing an'
Write-Host '     existing file and after Yes the file is replaced byte for byte; a path inside the stash folder is refused by name (G9, S16, G29);'
Write-Host ' 18. Reveal in File Explorer opens the stash folder with the item''s file selected (G9);'
Write-Host ' 19. in each of Discord, Slack and Microsoft Teams installed, composer focused: Ctrl+Alt+Space opens the flyout beside the caret within a'
Write-Host "     second, the footer reading ""Enter $([char]0xB7) Paste into <app>""; type two letters, Enter: the flyout hides, the picture is in the composer"
Write-Host '     and nothing is sent; repeat with the transparent PNG, the animated GIF, the animated WebP and three items; record per app what the'
Write-Host '     composer shows and whether the flyout opened beside the caret or at the pointer (T1) (G1, G8, N3);'
Write-Host " 20. over Notepad started as administrator, and over a window whose process is suspended, Enter copies and ""Copied $([char]0xB7) press Ctrl+V"" shows"
Write-Host '     above the tray without taking focus, six seconds, longer while hovered, the flyout hidden so that app is in front for its Ctrl+V, a pinned'
Write-Host '     window staying; the suspended one, resumed, shows no paste (G8, G2, G16, E6);'
Write-Host ' 21. Pause shortcuts in the tray menu (checked). Ctrl+Alt+Space does nothing. The tray shows pause bars. Open the stash'
Write-Host '     from the tray and open Settings. Both say "Shortcuts are paused" with Resume. In a 460-DIP flyout at 100% and 150%,'
Write-Host '     the hints, busy words and count keep their places. Click Resume in the footer, then pause again and use Tab and Space'
Write-Host '     on Resume in Settings. Each time the tray check clears, both lines go and Ctrl+Alt+Space opens the window again.'
Write-Host '     With a layout on which Ctrl+Alt+Space types a character, switching to it shows the warning badge and names the'
Write-Host '     shortcut in the tooltip and a notification within a second. Check both badges on light and dark taskbars. Start'
Write-Host '     recording from the tray while paused. During recording its red dot takes precedence, then the pause badge returns (G15, G33, G34);'
Write-Host ' 22. from a real click on the tray to a double-click on a tile with the pointer alone, the paste path runs with visible focus.'
Write-Host '     From the shortcut, type a search, select a match, Tab to the grid, open the preview with Space, then press Enter. Check visible focus'
Write-Host '     and the previewed picture on the clipboard throughout the keyboard-only route.'
Write-Host '     With at least three pictures in the current list and the first selected, summon over a composer with the search empty. Press Right,'
Write-Host '     Right, Enter. The search keeps focus until the handoff and the clipboard holds the third picture; the composer gets one paste.'
Write-Host '     With several pages of pictures, Tab to the grid. End selects and reveals the last picture and Home the first. Page Down and'
Write-Host '     Page Up select a picture one visible page away, in the closest column. Check the focus ring and Ctrl+C followed by a paste into'
Write-Host '     a composer. Repeat after changing the thumbnail size, in both the flyout and pinned window.'
Write-Host '     Search for several rows of matches, hide and summon with the search text selected, then press Shift+Down twice and'
Write-Host '     Shift+Up once. Check that focus and the selected text stay in the box and Ctrl+C copies the highlighted pictures in'
Write-Host '     grid order. Select text yourself with Shift+Left and Ctrl+C copies that text while Shift+Up and Shift+Down still extend'
Write-Host '     the grid selection. Clear the box, press Right, Tab, End, Page Up and Shift+Left. In the pinned window narrow the grid'
Write-Host '     enough to reflow its rows and check that the same pictures are selected and the moving end is visible. Press Ctrl+T,'
Write-Host '     type a tag and press Enter. Only the selected pictures get it, and the field stays open. Press Esc to return focus to'
Write-Host '     the grid, then Ctrl+, to open Settings (G1, G2, G5, G6, G7, G8, G9, G17).'
Write-Host ' 23. a picture copied with Copy image in the browser you use, then Ctrl+V in the search box, in the grid and the + menu''s Paste image'
Write-Host '     (listed with Ctrl+V after Import files...): each adds a "Pasted YYYY-MM-DD HH.MM.SS" PNG, first and selected, with its name open in edit,'
Write-Host '     transparent where the picture was, with a notice saying an animated picture is added by dragging its file in; files copied in File Explorer are'
Write-Host '     added as a drop would add them; from the search box copied words go into the box; from the grid a copied address, an empty'
Write-Host '     clipboard and copied words each get their notice and add nothing (G13, G2);'
Write-Host ' 24. over a chat, its composer focused, Ctrl+PrtScn dims every display and a drag shows its rectangle with its size; on release the'
Write-Host "     picture is in the stash and on the clipboard, the notification shows it titled Screenshot stashed, with ""On the clipboard $([char]0xB7) Ctrl+V pastes it"" and"
Write-Host '     its size on one line, its name in a box, and Edit and Undo whole on their own row at both scalings, and typing in the chat was not interrupted; a name typed'
Write-Host '     in the notification with Enter renames the item; a click anywhere else on it, outside its field, buttons and the close button, opens the'
Write-Host "     stash window with that item selected and no editor, its footer reading ""Enter $([char]0xB7) Paste into"" the chat, and the notification goes, as it"
Write-Host '     goes after its Edit, the editor open on the item, after whose Save Enter pastes the edited picture into the chat;'
Write-Host '     the notification has rounded corners;'
Write-Host '     the tray menu''s and the + menu''s Take a screenshot do the same; Esc and a click without a drag save nothing; the flyout, or the pinned'
Write-Host '     window, comes back as it was, and a hidden flyout or a pinned window minimised before the press, on either display, stays so'
Write-Host '     (G14, G3, G16, In use);'
Write-Host " 25. over a chat, its composer focused, Ctrl+Shift+PrtScn dims every display with ""Drag over what you want $([char]0xB7) release, then Record to start $([char]0xB7) Esc to cancel"";"
Write-Host '     a drag and release lift the dimming and show a thin red frame with the size and no REC, and a bar reading, left to right, Cancel, Up to 0:30,'
Write-Host '     Ctrl+Shift+PrtScn starts and stops and Record; the tray menu Pause shortcuts takes the shortcut words away while the bar shows, and its toggle back returns them,'
Write-Host '     the bar with rounded corners, light under the light theme and dark under the dark, Record, Stop and Cancel readable while hovered;'
Write-Host '     the region waits, .work\ stays empty, and the tray menu reads Start recording with no red dot; Cancel here closes both and adds nothing silently;'
Write-Host '     Record, the shortcut again, the tray''s Start recording and the + menu''s Record a clip each start it: REC appears with the size, the bar shows'
Write-Host '     time against 0:30, size growing and Ctrl+Shift+PrtScn stops, in the same place and size, Stop where Record was, so the pointer that clicked'
Write-Host '     Record rests on Stop, and Cancel still at the far left; a double-click on Record leaves it recording; the tray gets its red dot and'
Write-Host '     Stop recording; the bar stays beneath the region, above it'
Write-Host '     near the bottom of the display, or over its bottom edge for a region the height of the display; the chat keeps its keys and clicks inside the'
Write-Host '     region, and Esc does not end recording; Stop, the shortcut again, the tray''s Stop recording and the cap end it; Cancel during recording discards it;'
Write-Host '     the GIF is named Recording YYYY-MM-DD HH.MM.SS at Record in local time and lasts from that act to its end, excluding the wait, with the pointer'
Write-Host '     and nothing of the frame, bar or notification in it; its notification, titled Recording stashed, shows a frame and on one line its length,'
Write-Host '     that it is on the clipboard and its size, and offers Trim, and it pastes into a chat as a GIF;'
Write-Host '     the tray''s and + menu''s Record a clip also select a waiting region; the window comes back as it was, and one hidden or minimised before'
Write-Host '     the press, or restored and minimised again by you meanwhile, stays so (G15, G34, F5, F12, F4, G3, E3, G16, In use);'
Write-Host ' 26. with a picture copied in a browser, Win+Alt+V over a chat adds a "Pasted YYYY-MM-DD HH.MM.SS" PNG without opening a window;'
Write-Host '     its notification, titled Clipboard image stashed, shows the picture, its size, nothing of the clipboard, and that an animated picture is added by dragging its file in, the chat keeps'
Write-Host '     its keystrokes, and a name typed in the notification with Enter renames the item; with words or nothing on the clipboard a'
Write-Host '     notification says there is no image (G13, G16, In use);'
Write-Host ' 27. Ctrl+E on an item with a long name: the name ends with an ellipsis clear of the More options button, and of Undo, Redo and Compare once the first change shows them, also at the window''s smallest;'
Write-Host '     on the display of the other scaling the tooltips of Label and of Thin, Medium and Thick show their whole word;'
Write-Host '     on a transparent PNG: Meme text in Comic Sans MS with a fill and an outline colour, turned by its handle with Shift held,'
Write-Host '     an arrow, a box and a marker stroke, a blur and a black box; Save: the tile, the preview ("Edited here") and a paste into Paint and'
Write-Host '     Word show it as the editor did, record whether its transparency shows; Edit again: every layer live; Save as new item, and Revert to original with'
Write-Host '     its Undo; a JPEG saved once is not visibly degraded (G20, G21, G23, G24, G26, T2);'
Write-Host ' 28. on an animated GIF the editor plays the clip, Space pauses it, Left and Right step a frame and the filmstrip''s playhead follows;'
Write-Host '     Trim''s handles dim the frames outside them and a label''s bar over the filmstrip drags; the saved GIF plays the kept frames at'
Write-Host '     their pace with the label only in its range; a capture card''s Edit, or Trim on a clip''s, opens it there (G22, G25, G16);'
Write-Host ' 29. a right-click on one tile offers Open with... between Save a copy... and Reveal in File Explorer, and on three selected tiles it is'
Write-Host '     absent; it, and Open with... in the preview''s More options menu, open the Windows dialog listing the programs that open the'
Write-Host '     picture, the flyout staying up while it is open and hiding once Paint, chosen there, takes the focus; the picture changed and'
Write-Host "     saved in Paint: a notification above the tray reads ""Replaced $([char]0x201C)<name>$([char]0x201D) with the picture another program saved."""
Write-Host '     with Undo and its close button, six seconds, longer while hovered, without taking focus, and the window summoned again shows'
Write-Host '     the saved picture on the tile and in the preview; record how long the notification took to come; Undo brings the picture back as it was,'
Write-Host '     with its layers on an edited item, and the saved one is in the Recycle Bin; left to go by itself, the previous picture is there'
Write-Host '     instead; saved again in Paint while the item is open in the editor, it is taken only after Save or Cancel (G27, G2, G16, G19, G20, G29);'
Write-Host ' 30. with Paint still open on that picture, Quit ImageStash, save in Paint and start ImageStash again: the saved picture is the item''s'
Write-Host '     when the stash shows, with the notification and its Undo; once the item is deleted and its notice has gone, its folder under'
Write-Host '     %LOCALAPPDATA%\ImageStash\open-with\ is gone too (G27, G28, G18);'
Write-Host ' 31. the tray menu''s Settings, and the Settings button beside the + button, open "ImageStash settings" centred on the display: Shortcuts with the four fields,'
Write-Host '     Screenshots and recordings with Also copy, Maximum length and Record the mouse pointer, Appearance and startup with Theme, Thumbnail size and Start with Windows,'
Write-Host "     Your stash with the stash folder, Open folder and Move$([char]0x2026), and last Move to another PC with Export stash$([char]0x2026) and Import stash$([char]0x2026); at its foot a faint"
Write-Host '     "ImageStash <version>", the version this copy''s release is named by, which can be selected and copied; Theme and Thumbnail size show without scrolling; light and dark; made'
Write-Host '     as small as it goes, its rows wrap and it scrolls with nothing cut; Esc closes it, and asked again while open, from either, it comes forward (G32, F4, F10, L2);'
Write-Host " 32. a click on a shortcut field reads ""Press a new shortcut$([char]0x2026)"" with its $([char]0xD7), and the shortcuts do nothing until it ends; a combination another app holds,"
Write-Host '     Delete alone, Shift+A and Ctrl+V each get an amber line under the row saying why (Delete and Shift+A: add Ctrl, Alt or Win), the field'
Write-Host '     unchanged; with a second keyboard layout on which Ctrl+Alt+E types a character, that combination is refused as typing one; a free'
Write-Host '     combination shows in the field, the tray menu, the + menu and the empty stash, and works at once; the row then shows Reset before the'
Write-Host '     field, reached by Tab, which puts the default back, working at once, and goes (G32, G33, G34, F5, G2);'
Write-Host ' 33. with another program holding Win+Alt+V when ImageStash starts, at sign-in or by hand, a notification above the tray reads'
Write-Host '     "Win+Alt+V is used by another app, so Stash clipboard image has no shortcut." without taking focus, once, the stash window opening'
Write-Host '     only as that start opens it; its Choose another opens Settings on that row, or brings the open page forward there; the tray menu''s'
Write-Host '     Stash clipboard image and the empty stash''s row still show Win+Alt+V and say it is unavailable, and still run their act; the icon''s'
Write-Host '     tooltip names it with why. Settings opens on that row and shows why under the field. Once the other program lets it go,'
Write-Host '     recording it there registers it and clears the tooltip line and marks. The notification keeps its six seconds, longer'
Write-Host '     while hovered (G33, G16, G2, G34, G3);'
Write-Host ' 34. Theme set to Dark turns the page and the stash window dark at once, and they are dark after Quit and a new start; Also copy off: a'
Write-Host '     screenshot is in the stash and not on the clipboard; Maximum length 10 seconds: a recording stops itself at 0:10; Record the mouse'
Write-Host '     pointer off: the recording has no pointer in it; Start with Windows off: no ImageStash after signing in again (G32, F1, F10, G14, G15);'
Write-Host " 35. on your own stash, Settings' Move$([char]0x2026) beside Open folder opens a folder picker; choose an empty folder, on another drive too, and one a sync"
Write-Host '     service mirrors, used from this PC alone: while a recording runs, an edit is open or a notice''s Undo stands, the line under the path'
Write-Host "     reads ""Waiting for <what> before moving your stash$([char]0x2026)"" with the page's other rows greyed, then counts the files copied; the stash window"
Write-Host '     says "Moved your stash to <folder>."; File Explorer shows the new folder holding stash.db, the pictures and originals\, and the old'
Write-Host '     folder gone; after Quit and a new start every item, tag, favorite and edit is there (G30, G32, G35, R9, E2);'
Write-Host " 36. Move$([char]0x2026) to a folder holding a file, or to the stash folder itself, is refused on the row with why, and nothing moves (G30, G35);"
Write-Host ' 37. signed in as a second Windows account on the same PC while the first account''s ImageStash runs, launch a copy: it runs with its own'
Write-Host '     tray icon and its own empty stash, opening pinned with the empty state, and the first account''s stash is as it was; on a PC with one'
Write-Host '     account, check this in the built system instead: the one-instance hold is scoped to the Windows session and the default stash and'
Write-Host '     settings folders are the account''s own (Done when 5, E1, F6, S7);'
Write-Host ' 38. after the earlier-build phase, or with a stash and settings an earlier build saved: nothing looks different once the current build'
Write-Host '     opens them, the thumbnails at their size, the pinned window at its place, the tags, favorites and Recent as they were (G31, Done when 4);'
Write-Host " 39. Settings' Export stash$([char]0x2026) opens a save picker suggesting ""ImageStash export <date and time>.zip""; while it writes, the line under the row"
Write-Host "     names the export and the path with the page greyed, then says ""Exported your stash to <path>."" there and in the stash window, the stash as"
Write-Host '     it was. Signed in as a second Windows account (on a PC with one account, into a fresh stash with default settings standing in for'
Write-Host "     that account's, F6), Import stash$([char]0x2026) with that file: the row asks ""Replace your <n> items with the <m> in <file>?"" (on an empty stash,"
Write-Host '     "Replace your empty stash with the <m> items in <file>?"), <n> counting the whole stash whatever the grid shows, says your pictures, tags and'
Write-Host '     edits leave ImageStash (when the stash holds any), that the shortcuts, Also copy, the recording''s length and pointer, Start with Windows and'
Write-Host "     Theme are replaced, and that the Recycle Bin may not keep a large stash, with Export current stash first$([char]0x2026), Replace and Cancel,"
Write-Host "     none in the accent colour and Enter, until you Tab to one, pressing none of them; Export current stash first$([char]0x2026) runs Export stash$([char]0x2026) and comes"
Write-Host '     back to the same offer with nothing replaced, and refuses the offered file itself as its destination; Cancel changes nothing; Replace with'
Write-Host '     an edit open waits saying so under the row, then the stash window lists every exported item with its tags,'
Write-Host '     favorite, uses and edits, the exported Theme and shortcuts work at once, and the replaced folder is in the Recycle Bin; a picture chosen'
Write-Host '     instead is refused on the row as not an export. Back on the first account (or the first stash), importing the same file leaves the'
Write-Host '     stash as it was in content, its replaced files in the Recycle Bin (G36, G32, G29, G33, R9, Done when 4).'

if ($failures.Count -gt 0) {
    Write-Host "$($failures.Count) check(s) failed."
    exit 1
}
Write-Host 'Every check held.'
exit 0
