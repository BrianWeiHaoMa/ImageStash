<#
.SYNOPSIS
Records and renders ImageStash's reusable demo GIF or MP4 (default: docs\screenshots\demo.gif) from the current build.

Publishes ImageStash into %TEMP%, builds the licensed demo stash via DemoStashTests, opens a self-contained visual
stage (Friends Chat, Reaction Feed with a live animated rocket clip, and dark-themed Team Chat over a clean backdrop),
drives six real beats with keyboard shortcuts, real mouse input and UI Automation, records frames + timeline.json, and
invokes tools\render_demo_gif.py to produce an optimized animated GIF (or H.264 MP4 when -Output ends in .mp4).

Beats:
  1. Paste into Friends Chat (Ctrl+Alt+Space -> type "my" -> double-click "ON MY WAY" -> pasted inline).
  2. Screenshot straight to stash (Ctrl+PrtScn -> drag photo on Reaction Feed).
  3. Record a GIF clip (Ctrl+Shift+PrtScn -> drag live animated rocket clip -> Record -> Stop).
  4. Browse grid & tag (open pinned grid -> Ctrl+T -> tag "hype").
  5. Layered editor (Ctrl+E on new GIF -> Trim nudge -> Text Meme "SHIP IT" -> Ctrl+S).
  6. Paste into Team Chat (Ctrl+Alt+Space -> type "hype" -> double-click -> animated GIF plays in dark Team Chat).

Pass -ReuseCapture <dir> to re-render an existing capture without touching the desktop or running ImageStash.
Pass -SaveCapture <dir> to keep the raw PNG frames and timeline.json for fast re-rendering later.

Run from Windows PowerShell 5.1 (never Git Bash) on the interactive desktop, with ImageStash not running and
%LOCALAPPDATA%\ImageStash absent (just like tools\make-readme-screenshots.ps1).

.EXAMPLE
powershell.exe -NoProfile -File tools/make-demo-gif.ps1
.EXAMPLE
powershell.exe -NoProfile -File tools/make-demo-gif.ps1 -SaveCapture C:\Temp\demo-cap
.EXAMPLE
powershell.exe -NoProfile -File tools/make-demo-gif.ps1 -ReuseCapture C:\Temp\demo-cap -NoLabels
.EXAMPLE
powershell.exe -NoProfile -File tools/make-demo-gif.ps1 -Output docs\screenshots\demo.mp4 -SaveCapture C:\Temp\demo-cap
#>
param(
    [string] $Output = '',
    [string] $ReuseCapture = '',
    [string] $SaveCapture = '',
    [int] $Width = 840,
    [int] $Fps = 12,
    [double] $MaxMb = 7.5,
    [double] $Speed = 1.0,
    [switch] $NoLabels,
    [switch] $NoCursor
)
$ErrorActionPreference = 'Stop'
$repository = Split-Path $PSScriptRoot -Parent
function Resolve-CallerPath([string] $path) {
    $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($path)
}
$Output = if ($Output) { Resolve-CallerPath $Output } else { Join-Path $repository 'docs\screenshots\demo.gif' }
if ([IO.Path]::GetExtension($Output).Equals('.mp4', [StringComparison]::OrdinalIgnoreCase)) {
    if (-not $PSBoundParameters.ContainsKey('Width')) { $Width = 1440 }
    if (-not $PSBoundParameters.ContainsKey('Fps')) { $Fps = 24 }
}
if ($ReuseCapture) { $ReuseCapture = Resolve-CallerPath $ReuseCapture }
if ($SaveCapture) { $SaveCapture = Resolve-CallerPath $SaveCapture }
$renderer = Join-Path $PSScriptRoot 'render_demo_gif.py'
$stageSource = Join-Path $PSScriptRoot 'demo-stage.cs'
$deskSource = Join-Path $PSScriptRoot 'demo-desk.cs'
$photoAsset = Join-Path $repository 'tests\ImageStash.Tests\DemoPictures\sunflower.jpg'
$appData = Join-Path $env:LOCALAPPDATA 'ImageStash'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$dot = [char]0xB7

if (($Width -le 0) -or ($Fps -le 0) -or [double]::IsNaN($MaxMb) -or [double]::IsInfinity($MaxMb) -or ($MaxMb -le 0) -or [double]::IsNaN($Speed) -or [double]::IsInfinity($Speed) -or ($Speed -le 0)) {
    Write-Host 'refused: -Width, -Fps, -MaxMb, and -Speed must be finite positive numbers'
    exit 1
}

function Invoke-Renderer([string] $captureDir, [string] $gifOut) {
    $argsList = @(
        $renderer,
        '--input', $captureDir,
        '--output', $gifOut,
        '--width', $Width.ToString(),
        '--fps', $Fps.ToString(),
        '--max-mb', $MaxMb.ToString([Globalization.CultureInfo]::InvariantCulture),
        '--speed', $Speed.ToString([Globalization.CultureInfo]::InvariantCulture)
    )
    if ($NoLabels) { $argsList += '--no-labels' }
    if ($NoCursor) { $argsList += '--no-cursor' }
    & python @argsList
    if ($LASTEXITCODE -ne 0) { throw "render_demo_gif.py failed (exit $LASTEXITCODE)" }
}

if (-not (Test-Path -LiteralPath $renderer)) { Write-Host "refused: missing $renderer"; exit 1 }
$pythonCmd = Get-Command python -ErrorAction SilentlyContinue
if (-not $pythonCmd) { Write-Host 'refused: python was not found on PATH'; exit 1 }
& python -c "import PIL" 2>$null
if ($LASTEXITCODE -ne 0) { Write-Host 'refused: Python Pillow (PIL) is not installed'; exit 1 }

# Fast offline re-render path: no desktop interaction, safe even while ImageStash runs.
if ($ReuseCapture) {
    if (-not (Test-Path -LiteralPath (Join-Path $ReuseCapture 'timeline.json'))) {
        Write-Host "refused: no timeline.json found under $ReuseCapture"
        exit 1
    }
    Invoke-Renderer $ReuseCapture $Output
    exit 0
}

foreach ($req in @($stageSource, $deskSource, $photoAsset)) {
    if (-not (Test-Path -LiteralPath $req)) { Write-Host "refused: missing $req"; exit 1 }
}

$found = @(Get-Process -Name ImageStash.Windows -ErrorAction SilentlyContinue)
if ($found.Count -gt 0) {
    Write-Host "refused: ImageStash is running (process $($found[0].Id), $($found[0].Path)); quit it from its tray menu, then run this again."
    exit 1
}
if (Test-Path -LiteralPath $appData) {
    Write-Host "refused: $appData exists, and the published copy would run over it; move it aside, then run this again."
    exit 1
}

. (Join-Path $PSScriptRoot 'stash-windows.ps1')
Add-Type -AssemblyName System.Drawing, System.Windows.Forms, UIAutomationClient, UIAutomationTypes
Add-Type -Path $deskSource -ReferencedAssemblies System.Drawing

$deskMismatch = [ImageStashDemo.DemoDesk]::DesktopMismatch()
if ($deskMismatch) {
    Write-Host "refused: $deskMismatch; run this from a normal PowerShell window on the interactive desktop."
    exit 1
}

function Holds([scriptblock] $condition) { try { [bool](& $condition) } catch { $false } }

function WaitFor([scriptblock] $condition, [int] $milliseconds) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.ElapsedMilliseconds -lt $milliseconds) {
        if (Holds $condition) { return $true }
        Start-Sleep -Milliseconds 35
    }
    return (Holds $condition)
}

function Need([bool] $held, [string] $what) { if (-not $held) { throw $what } }

$buttonType = [Windows.Automation.ControlType]::Button
$editType = [Windows.Automation.ControlType]::Edit
$textType = [Windows.Automation.ControlType]::Text

function Elements($root, [int] $procId, [string] $name, $type) {
    $conds = @([Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $procId))
    if ($type) { $conds += [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, $type) }
    $cond = if ($conds.Count -eq 1) { $conds[0] } else { [Windows.Automation.AndCondition]::new([Windows.Automation.Condition[]]$conds) }
    @($root.FindAll([Windows.Automation.TreeScope]::Descendants, $cond) | Where-Object { (-not $name) -or ($_.Current.Name -eq $name) })
}

function One($foundItems, [string] $what) {
    $all = @($foundItems | Where-Object { $null -ne $_ })
    Need ($all.Count -eq 1) "$what is there once: $($all.Count) found"
    $all[0]
}

function StashWindow { [ImageStashDemo.DemoDesk]::Titled($copy.Id, 'ImageStash') }
# Returns '', 'flyout', or 'pinned' for the 'ImageStash' window alone, ignoring visible capture notifications.
function StashState {
    $hwnd = StashWindow
    if ($hwnd -eq [IntPtr]::Zero) { return '' }
    if ([ImageStashDemo.DemoDesk]::HasCaption($hwnd)) { return 'pinned' }
    return 'flyout'
}
function StashRoot { [Windows.Automation.AutomationElement]::FromHandle((StashWindow)) }
function Counted($root) { @(Elements $root $copy.Id '' $textType | ForEach-Object { $_.Current.Name } | Where-Object { $_ -match '^\d+ items?\b' }) -join ' | ' }
function Footer($root) { @(Elements $root $copy.Id '' $textType | ForEach-Object { $_.Current.Name } | Where-Object { $_ -like "Enter $dot *" -or $_ -like "Ctrl+C $dot *" }) -join ' | ' }
function SearchText($root) { (One (Elements $root $copy.Id 'Search your stash' $editType) 'the search box').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value }

function TypeSlow([string] $words, [int] $delayMs = 155) {
    foreach ($ch in $words.ToUpperInvariant().ToCharArray()) {
        $code = [int]$ch
        $ok = ($code -eq 0x20) -or (($code -ge 0x30) -and ($code -le 0x39)) -or (($code -ge 0x41) -and ($code -le 0x5A))
        if (-not $ok) { throw "TypeSlow only supports ASCII letters, digits, and spaces (got '$ch')" }
        $null = [ImageStashDemo.DemoDesk]::Press([uint16]$code)
        Start-Sleep -Milliseconds $delayMs
    }
}

function GlideAndClick($element, $recorder, [int] $glideMs = 260) {
    $box = $element.Current.BoundingRectangle
    $cx = [int]($box.X + $box.Width / 2)
    $cy = [int]($box.Y + $box.Height / 2)
    [ImageStashDemo.DemoDesk]::GlideTo($cx, $cy, $glideMs)
    Start-Sleep -Milliseconds 60
    $recorder.RecordClick($cx, $cy, 'click')
    [ImageStashDemo.DemoDesk]::Click($cx, $cy)
}

function FirstTileCenter($root, [double] $scaleFactor) {
    $recent = One (Elements $root $copy.Id 'Recent' $buttonType) 'the Recent chip'
    $r = $recent.Current.BoundingRectangle
    @([int]($r.X + 65 * $scaleFactor), [int]($r.Bottom + 58 * $scaleFactor))
}

function StoredRunValue {
    $key = Get-Item -Path $runKey
    if ($key.GetValueNames() -notcontains 'ImageStash') { return $null }
    @{ Kind = $key.GetValueKind('ImageStash'); Data = $key.GetValue('ImageStash', $null, 'DoNotExpandEnvironmentNames') }
}

function RemoveFolder([string] $path) {
    for ($attempt = 1; Test-Path -LiteralPath $path; $attempt++) {
        try { Remove-Item -LiteralPath $path -Recurse -Force }
        catch { if ($attempt -ge 20) { throw }; Start-Sleep -Milliseconds 400 }
    }
}

function BuildLauncher([string] $exePath, [string] $title, [string] $stageDll) {
    $src = @"
using System;
using System.Reflection;
[assembly: AssemblyTitle("$title")]
[assembly: AssemblyProduct("$title")]
public static class Launcher {
    [STAThread]
    public static void Main(string[] args) { ImageStashDemo.StageApp.Run(args); }
}
"@
    Add-Type -OutputAssembly $exePath -OutputType WindowsApplication -ReferencedAssemblies $stageDll, System.Windows.Forms, System.Drawing -TypeDefinition $src
}

$scale = [ImageStashDemo.DemoDesk]::Scale()
$area = [ImageStashDemo.DemoDesk]::WorkArea()
$workW = ($area[2] - $area[0]) / $scale
$workH = ($area[3] - $area[1]) / $scale
if (($workW -lt 980) -or ($workH -lt 660)) {
    Write-Host "refused: primary display working area (${workW}x${workH} DIP) is smaller than the 980x660 DIP stage needed."
    exit 1
}

$work = Join-Path $env:TEMP ('ImageStash-demo-gif-' + [guid]::NewGuid().ToString('N'))
$publish = Join-Path $work 'publish'
$exe = Join-Path $publish 'ImageStash.Windows.exe'
$stash = Join-Path $work 'stash'
$stageDir = Join-Path $work 'stage'
$captureDir = if ($SaveCapture) { $SaveCapture } else { Join-Path $work 'capture' }
$runBefore = StoredRunValue
$pointerBefore = [ImageStashDemo.DemoDesk]::Pointer()
$createdAppData = $false
$copy = $null
$recorder = $null
$stageProcs = New-Object System.Collections.Generic.List[Diagnostics.Process]
$beat = 'setup'
$failure = $null
$untidy = New-Object System.Collections.Generic.List[string]

function Tidy([string] $what, [scriptblock] $step) {
    try { & $step } catch { $untidy.Add("${what}: $($_.Exception.Message)") }
}

function StopProc($proc) {
    if ($proc -and -not $proc.HasExited) {
        $proc.Kill()
        $null = $proc.WaitForExit(4000)
    }
}

function QuoteArg([string] $value) {
    if ($value -eq '') { return '""' }
    if ($value -notmatch '[\s"]') { return $value }
    $escaped = $value -replace '(\\*)"', '$1$1\"'
    $escaped = $escaped -replace '(\\+)$', '$1$1'
    "`"$escaped`""
}

function StartStage([string] $exePath, [string[]] $argList, [string] $expectedTitle) {
    # PowerShell 5.1 joins string[] -ArgumentList with spaces without quoting elements containing spaces.
    $argLine = ($argList | ForEach-Object { QuoteArg $_ }) -join ' '
    $p = Start-Process -FilePath $exePath -ArgumentList $argLine -PassThru
    $stageProcs.Add($p)
    Need (WaitFor { [ImageStashDemo.DemoDesk]::Titled($p.Id, $expectedTitle) -ne [IntPtr]::Zero } 15000) "stage window '$expectedTitle' did not appear"
    $p
}

function SummonFlyoutOver([IntPtr] $targetHwnd, [string] $targetName) {
    $frame = [ImageStashDemo.DemoDesk]::FrameRect($targetHwnd)
    for ($attempt = 1; $attempt -le 5; $attempt++) {
        [ImageStashDemo.DemoDesk]::Click([int](($frame[0] + $frame[2]) / 2), $frame[1] + [int](14 * $scale))
        Need (WaitFor { [ImageStashDemo.DemoDesk]::Foreground() -eq $targetHwnd } 5000) "$targetName did not come to front"
        Need (WaitFor { $null -ne [ImageStashDemo.DemoDesk]::Caret($targetHwnd) } 3000) "$targetName composer has no caret"
        $null = [ImageStashDemo.DemoDesk]::Press([uint16[]]@(0x11, 0x12, 0x20))
        if (WaitFor { (StashState) -eq 'flyout' } 3000) { return }
    }
    throw "Ctrl+Alt+Space did not summon flyout over $targetName"
}

try {
    New-Item -ItemType Directory -Path $stageDir, $captureDir -Force | Out-Null
    # Clear stale frames from any previous -SaveCapture run so no extra files linger.
    Get-ChildItem -LiteralPath $captureDir -Filter 'frame_*.png' -File -ErrorAction SilentlyContinue | Remove-Item -Force
    Remove-Item -LiteralPath (Join-Path $captureDir 'timeline.json') -Force -ErrorAction SilentlyContinue

    # Stage geometry: 960x640 DIP backdrop; 860x550 DIP inner windows leaving 68 DIP at the bottom for the pill.
    $stageX = [int]($area[0] + [math]::Round(($area[2] - $area[0] - 960 * $scale) / 2))
    $stageY = [int]($area[1] + [math]::Round(($area[3] - $area[1] - 640 * $scale) / 2))
    $stageW = [int][math]::Round(960 * $scale)
    $stageH = [int][math]::Round(640 * $scale)
    $winX = $stageX + [int][math]::Round(50 * $scale)
    $winY = $stageY + [int][math]::Round(22 * $scale)
    $winW = [int][math]::Round(860 * $scale)
    $winH = [int][math]::Round(550 * $scale)
    $scaleStr = $scale.ToString([Globalization.CultureInfo]::InvariantCulture)

    # Publish ImageStash and build the licensed demo stash.
    & (Join-Path $PSScriptRoot 'publish.ps1') -Output $publish | Out-Host
    $env:IMAGESTASH_README_STASH = $stash
    try { & dotnet test (Join-Path $repository 'tests\ImageStash.Tests') --filter 'FullyQualifiedName~DemoStash' | Out-Host }
    finally { Remove-Item -Path Env:\IMAGESTASH_README_STASH -ErrorAction SilentlyContinue }
    Need (($LASTEXITCODE -eq 0) -and (Test-Path (Join-Path $stash 'stash.db'))) "DemoStashTests did not build $stash (exit $LASTEXITCODE)"

    # Compile DemoStage.dll + named launchers so ImageStash's footer displays real app names.
    $stageDll = Join-Path $stageDir 'DemoStage.dll'
    Add-Type -Path $stageSource -OutputAssembly $stageDll -OutputType Library -ReferencedAssemblies System.Windows.Forms, System.Drawing
    $backdropExe = Join-Path $stageDir 'DemoBackdrop.exe'
    $friendsExe = Join-Path $stageDir 'Friends Chat.exe'
    $mediaExe = Join-Path $stageDir 'DemoMedia.exe'
    $teamExe = Join-Path $stageDir 'Team Chat.exe'
    BuildLauncher $backdropExe 'ImageStash Demo Backdrop' $stageDll
    BuildLauncher $friendsExe 'Friends Chat' $stageDll
    BuildLauncher $mediaExe 'Reaction Feed' $stageDll
    BuildLauncher $teamExe 'Team Chat' $stageDll

    # Configure ImageStash over the demo stash at stage-matched sizes.
    New-Item -ItemType Directory -Path $appData | Out-Null
    $createdAppData = $true
    $settings = [ordered]@{
        version = 1; stashFolder = $stash; theme = 'light'; thumbnailSize = 'medium'
        # Matches WindowSize.Minimum (458x508 DIP) in Settings.cs; smaller values are clamped up at runtime.
        flyoutSize = [ordered]@{ width = 458; height = 508 }
        pinnedSize = [ordered]@{ width = 860; height = 550 }
        pinnedPosition = [ordered]@{ x = $winX; y = $winY }
    }
    [IO.File]::WriteAllText((Join-Path $appData 'settings.json'), ($settings | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))

    # Start ImageStash at sign-in and warm up its stash + thumbnail cache before recording.
    $copy = Start-Process -FilePath $exe -ArgumentList ([StashWindows]::SignInArgument) -PassThru
    $shownAfter = -1
    $null = WaitFor { $script:shownAfter = [StashWindows]::ClickTrayIcon($copy.Id, 2000); $script:shownAfter -ge 0 } 60000
    Need ($shownAfter -ge 0) 'ImageStash never showed its window from the tray'
    Need (WaitFor { (Counted (StashRoot)) -ne '' } 20000) 'ImageStash never listed the demo stash'
    if (-not (WaitFor { [ImageStashDemo.DemoDesk]::Foreground() -eq (StashWindow) } 2000)) {
        $box = (One (Elements (StashRoot) $copy.Id 'Search your stash' $editType) 'the search box').Current.BoundingRectangle
        [ImageStashDemo.DemoDesk]::Click([int]($box.X + $box.Width / 2), [int]($box.Y + $box.Height / 2))
        Need (WaitFor { [ImageStashDemo.DemoDesk]::Foreground() -eq (StashWindow) } 3000) 'ImageStash window did not take foreground'
    }
    $null = [ImageStashDemo.DemoDesk]::Press([uint16[]]@(0x1B))
    Need (WaitFor { (StashState) -eq '' } 5000) 'Esc did not hide the warm-up window'

    # Open the clean stage backdrop and start the background frame recorder (initially paused).
    $backdrop = StartStage $backdropExe @('backdrop', "$stageX", "$stageY", "$stageW", "$stageH", $scaleStr) 'ImageStash Demo Backdrop'
    $backdropHwnd = [ImageStashDemo.DemoDesk]::Titled($backdrop.Id, 'ImageStash Demo Backdrop')
    [ImageStashDemo.DemoDesk]::RaiseWindow($backdropHwnd)
    $recorder = New-Object ImageStashDemo.StageRecorder $captureDir, $stageX, $stageY, $stageW, $stageH, $scale, $Fps
    $recorder.Start()

    # =========================================================================
    # BEAT 1: Hook — Real back-and-forth chat + Ctrl+Alt+Space + double-click paste
    # =========================================================================
    $beat = 'paste1'
    $friendsMarker = Join-Path $stageDir 'friends.pasted'
    $friends = StartStage $friendsExe @('friends', "$winX", "$winY", "$winW", "$winH", $scaleStr, $friendsMarker) 'Friends Chat'
    $friendsHwnd = [ImageStashDemo.DemoDesk]::Titled($friends.Id, 'Friends Chat')
    [ImageStashDemo.DemoDesk]::RaiseWindow($backdropHwnd)
    [ImageStashDemo.DemoDesk]::RaiseWindow($friendsHwnd)
    $friendsFrame = [ImageStashDemo.DemoDesk]::FrameRect($friendsHwnd)
    [ImageStashDemo.DemoDesk]::Click([int](($friendsFrame[0] + $friendsFrame[2]) / 2), $friendsFrame[1] + [int](14 * $scale))
    Need (WaitFor { [ImageStashDemo.DemoDesk]::Foreground() -eq $friendsHwnd } 5000) 'Friends Chat did not come to front'
    Need (WaitFor { $null -ne [ImageStashDemo.DemoDesk]::Caret($friendsHwnd) } 3000) 'Friends Chat composer has no caret'
    [ImageStashDemo.DemoDesk]::MovePointer([int]($stageX + 460 * $scale), [int]($stageY + 340 * $scale))

    $recorder.SetCue('paste1', [string[]]@('Ctrl', 'Alt', 'Space'), 'Search & double-click to paste', $true, $true)
    $recorder.Resume()
    Start-Sleep -Milliseconds 650

    # Type and send a normal chat reply first so the live back-and-forth context is unmistakable.
    TypeSlow 'leaving now' 95
    Start-Sleep -Milliseconds 240
    $null = [ImageStashDemo.DemoDesk]::Press([uint16[]]@(0x0D))
    Start-Sleep -Milliseconds 440

    # Start typing the next line, then summon ImageStash right at the caret to drop in a reaction.
    TypeSlow 'be right there ' 90
    Start-Sleep -Milliseconds 260

    SummonFlyoutOver $friendsHwnd 'Friends Chat'
    $root = StashRoot
    Need (WaitFor { (Footer $root) -like "*Paste into Friends Chat*" } 4000) "footer did not name Friends Chat: '$(Footer $root)'"
    Start-Sleep -Milliseconds 420

    TypeSlow 'my' 175
    Need (WaitFor { ((SearchText $root) -eq 'my') -and ((Counted $root) -like '1 item*') } 4000) 'typing "my" did not narrow to 1 item'
    Start-Sleep -Milliseconds 380

    $tile = FirstTileCenter $root $scale
    [ImageStashDemo.DemoDesk]::GlideTo($tile[0], $tile[1], 400)
    Start-Sleep -Milliseconds 110
    $recorder.RecordClick($tile[0], $tile[1], 'double')
    [ImageStashDemo.DemoDesk]::DoubleClick($tile[0], $tile[1])

    Need (WaitFor { ((StashState) -eq '') -and (Test-Path -LiteralPath $friendsMarker) } 6000) 'double-click did not paste ON MY WAY into Friends Chat'
    # Pause briefly so viewers see the reaction landed with "be right there" still unsent, then send it with Enter.
    Start-Sleep -Milliseconds 560
    $null = [ImageStashDemo.DemoDesk]::Press([uint16[]]@(0x0D))
    Start-Sleep -Milliseconds 360
    $recorder.Pause()
    $recorder.HoldLastFrame(1200)
    StopProc $friends
    Write-Host 'captured beat 1 (paste1)'

    # =========================================================================
    # BEAT 2: Screenshot straight to stash (Ctrl+PrtScn)
    # =========================================================================
    $beat = 'screenshot'
    $mediaRectsFile = Join-Path $stageDir 'media.rects'
    $media = StartStage $mediaExe @('media', "$winX", "$winY", "$winW", "$winH", $scaleStr, $photoAsset, $mediaRectsFile) 'Reaction Feed'
    $mediaHwnd = [ImageStashDemo.DemoDesk]::Titled($media.Id, 'Reaction Feed')
    [ImageStashDemo.DemoDesk]::RaiseWindow($backdropHwnd)
    [ImageStashDemo.DemoDesk]::RaiseWindow($mediaHwnd)
    Start-Sleep -Milliseconds 150
    $mediaFrame = [ImageStashDemo.DemoDesk]::FrameRect($mediaHwnd)
    [ImageStashDemo.DemoDesk]::Click([int](($mediaFrame[0] + $mediaFrame[2]) / 2), $mediaFrame[1] + [int](14 * $scale))
    Need (WaitFor { [ImageStashDemo.DemoDesk]::Foreground() -eq $mediaHwnd } 5000) 'Reaction Feed did not come to front'
    Need (WaitFor { Test-Path -LiteralPath $mediaRectsFile } 5000) 'Reaction Feed did not report target rects'
    $rectParts = (Get-Content -LiteralPath $mediaRectsFile -Raw).Trim().Split('|')
    $pCoords = $rectParts[0].Split(',') | ForEach-Object { [int]$_ }
    $cCoords = $rectParts[1].Split(',') | ForEach-Object { [int]$_ }
    $pad = [int][math]::Round(10 * $scale)

    [ImageStashDemo.DemoDesk]::MovePointer($pCoords[0] + $pad, $pCoords[1] + $pad)
    $recorder.SetCue('screenshot', [string[]]@('Ctrl', 'PrtScn'), 'Screenshot straight to stash', $true, $true)
    $recorder.Resume()
    # Give viewers a clear moment to take in the new Reaction Feed scene before capturing.
    Start-Sleep -Milliseconds 1100

    $null = [ImageStashDemo.DemoDesk]::Press([uint16[]]@(0x11, 0x2C))
    Need (WaitFor { ([ImageStashDemo.DemoDesk]::TitledAll($copy.Id, 'ImageStash screenshot')).Count -ge 1 } 4000) 'Ctrl+PrtScn did not open screenshot overlay'
    Start-Sleep -Milliseconds 300
    [ImageStashDemo.DemoDesk]::SmoothDrag(
        $pCoords[0] + $pad, $pCoords[1] + $pad,
        $pCoords[2] - $pad, $pCoords[3] - $pad, 640)
    Need (WaitFor { ([ImageStashDemo.DemoDesk]::TitledAll($copy.Id, 'ImageStash screenshot')).Count -eq 0 } 5000) 'screenshot overlay did not close after drag'
    # Clear breathing room between the screenshot capture and moving into GIF recording.
    Start-Sleep -Milliseconds 1000
    Write-Host 'captured beat 2 (screenshot)'

    # =========================================================================
    # BEAT 3: Record a GIF clip (Ctrl+Shift+PrtScn)
    # =========================================================================
    $beat = 'record'
    $clipLeft = $cCoords[0] + $pad
    $clipTop = $cCoords[1] + $pad
    $clipRight = $cCoords[2] - $pad
    $clipBottom = $cCoords[3] - $pad
    $recorder.SetCue('record', [string[]]@('Ctrl', 'Shift', 'PrtScn'), 'Record a region as a GIF', $true, $false)
    [ImageStashDemo.DemoDesk]::GlideTo($clipLeft, $clipTop, 340)
    Start-Sleep -Milliseconds 200

    $null = [ImageStashDemo.DemoDesk]::Press([uint16[]]@(0x11, 0x10, 0x2C))
    Need (WaitFor { ([ImageStashDemo.DemoDesk]::TitledAll($copy.Id, 'ImageStash record a clip')).Count -ge 1 } 4000) 'Ctrl+Shift+PrtScn did not open record overlay'
    Start-Sleep -Milliseconds 280
    [ImageStashDemo.DemoDesk]::SmoothDrag($clipLeft, $clipTop, $clipRight, $clipBottom, 640)
    Need (WaitFor { ([ImageStashDemo.DemoDesk]::TitledAll($copy.Id, 'ImageStash recording')).Count -eq 1 -and ([ImageStashDemo.DemoDesk]::TitledAll($copy.Id, 'ImageStash recording bar')).Count -eq 1 } 4000) 'recording frame and bar did not appear'

    # Use the exact dragged clip rectangle so the red border hugs the clip (RecordingFrame's window extends above it for its own label).
    $recorder.SetRecordingRect($clipLeft, $clipTop, $clipRight - $clipLeft, $clipBottom - $clipTop, $false)
    Start-Sleep -Milliseconds 340

    # Start recording via shortcut; draw faithful REC overlay over the dragged clip rect.
    $null = [ImageStashDemo.DemoDesk]::Press([uint16[]]@(0x11, 0x10, 0x2C))
    $barRoot = [Windows.Automation.AutomationElement]::FromHandle([ImageStashDemo.DemoDesk]::Titled($copy.Id, 'ImageStash recording bar'))
    Need (WaitFor { (Elements $barRoot $copy.Id 'Stop' $buttonType).Count -eq 1 } 4000) 'recording did not start (Stop button not shown)'
    $recorder.SetRecordingRect($clipLeft, $clipTop, $clipRight - $clipLeft, $clipBottom - $clipTop, $true)
    Start-Sleep -Milliseconds 1600

    # Stop recording via shortcut; pause while the GIF finishes saving to stash.
    $null = [ImageStashDemo.DemoDesk]::Press([uint16[]]@(0x11, 0x10, 0x2C))
    $recorder.ClearRecording()
    $recorder.Pause()
    Need (WaitFor { ([ImageStashDemo.DemoDesk]::TitledAll($copy.Id, 'ImageStash recording')).Count -eq 0 -and ([ImageStashDemo.DemoDesk]::TitledAll($copy.Id, 'ImageStash recording bar')).Count -eq 0 } 15000) 'recording did not finish cleanly'
    StopProc $media
    Write-Host 'captured beat 3 (record)'

    # =========================================================================
    # BEAT 4: Browse full grid & tag the new GIF (Ctrl+T)
    # =========================================================================
    $beat = 'tag'
    [ImageStashDemo.DemoDesk]::RaiseWindow($backdropHwnd)
    $null = [StashWindows]::ClickTrayIcon($copy.Id, 4000)
    Need (WaitFor { (StashState) -ne '' } 5000) 'stash window did not open for grid beat'
    [ImageStashDemo.DemoDesk]::RaiseWindow((StashWindow))
    $root = StashRoot
    $searchElem = One (Elements $root $copy.Id 'Search your stash' $editType) 'the search box'
    $sb = $searchElem.Current.BoundingRectangle
    [ImageStashDemo.DemoDesk]::Click([int]($sb.X + $sb.Width / 2), [int]($sb.Y + $sb.Height / 2))
    Need (WaitFor { [ImageStashDemo.DemoDesk]::Foreground() -eq (StashWindow) } 3000) 'stash window did not take foreground'
    if ((SearchText $root) -ne '') {
        $null = [ImageStashDemo.DemoDesk]::Press([uint16[]]@(0x1B))
        Need (WaitFor { (SearchText $root) -eq '' } 3000) 'Esc did not clear search'
    }
    $allBtn = One (Elements $root $copy.Id 'All' $buttonType) 'the All chip'
    $ab = $allBtn.Current.BoundingRectangle
    [ImageStashDemo.DemoDesk]::Click([int]($ab.X + $ab.Width / 2), [int]($ab.Y + $ab.Height / 2))
    Need (WaitFor { (Counted $root) -like '15 items*' } 10000) "All did not count 15 items (13 demo + 2 captures): $(Counted $root)"

    if ((Elements $root $copy.Id 'Keep open' $buttonType).Count -eq 1) {
        $pinBtn = One (Elements $root $copy.Id 'Keep open' $buttonType) 'Keep open'
        $pb = $pinBtn.Current.BoundingRectangle
        [ImageStashDemo.DemoDesk]::Click([int]($pb.X + $pb.Width / 2), [int]($pb.Y + $pb.Height / 2))
        Need (WaitFor { (StashState) -eq 'pinned' } 4000) 'Keep open did not switch to pinned window'
    }
    [ImageStashDemo.DemoDesk]::RaiseWindow($backdropHwnd)
    [ImageStashDemo.DemoDesk]::RaiseWindow((StashWindow))
    $root = StashRoot
    # Select the newest item (top-left tile: our fresh rocket GIF).
    $firstTile = FirstTileCenter $root $scale
    [ImageStashDemo.DemoDesk]::Click($firstTile[0], $firstTile[1])
    Start-Sleep -Milliseconds 350

    $recorder.SetCue('tag', [string[]]@('Ctrl', 'T'), 'Organize with tags & instant search', $true, $true)
    $recorder.Resume()
    Start-Sleep -Milliseconds 850

    $null = [ImageStashDemo.DemoDesk]::Press([uint16[]]@(0x11, 0x54))
    Need (WaitFor { (Elements $root $copy.Id "Add tags $dot Ctrl+T" $editType).Count -eq 1 } 4000) 'Ctrl+T did not open the tag overlay'
    Start-Sleep -Milliseconds 300
    # Add three distinct tags in a row so multi-tag support is unmistakable.
    foreach ($tagWord in @('hype', 'rocket', 'launch')) {
        TypeSlow $tagWord 135
        Start-Sleep -Milliseconds 220
        $null = [ImageStashDemo.DemoDesk]::Press([uint16[]]@(0x0D))
        Need (WaitFor { (Elements $root $copy.Id "Remove tag $tagWord" $buttonType).Count -eq 1 } 4000) "Enter did not apply the $tagWord tag"
        Start-Sleep -Milliseconds $(if ($tagWord -eq 'launch') { 850 } else { 260 })
    }
    $null = [ImageStashDemo.DemoDesk]::Press([uint16[]]@(0x1B))
    Need (WaitFor { (Elements $root $copy.Id 'Remove tag launch' $buttonType).Count -eq 0 } 3000) 'Esc did not close the tag overlay'
    Start-Sleep -Milliseconds 320
    Write-Host 'captured beat 4 (tag)'

    # =========================================================================
    # BEAT 5: Layered Editor — Trim nudge + Meme caption "SHIP IT" (Ctrl+E)
    # =========================================================================
    $beat = 'edit'
    $recorder.SetCue('edit', [string[]]@('Ctrl', 'E'), 'Caption, draw, blur & trim · original kept', $true, $false)
    $null = [ImageStashDemo.DemoDesk]::Press([uint16[]]@(0x11, 0x45))
    # Pause capture while waiting for EditorOverlay to finish opening (avoids UIA E_FAIL per make-readme-screenshots.ps1).
    $recorder.Pause()
    Start-Sleep -Milliseconds 2600
    $root = StashRoot
    Need (WaitFor { (Elements $root $copy.Id 'Trim' $buttonType).Count -eq 1 -and (Elements $root $copy.Id 'Text' $buttonType).Count -eq 1 -and (Elements $root $copy.Id 'Filmstrip' $null).Count -eq 1 } 6000) 'Ctrl+E did not open the editor on the animated GIF with Trim, Text and Filmstrip'

    $recorder.Resume()
    Start-Sleep -Milliseconds 600

    # Quick Trim handle nudge on the filmstrip.
    $trimBtn = One (Elements $root $copy.Id 'Trim' $buttonType) 'Trim tool'
    GlideAndClick $trimBtn $recorder 290
    Start-Sleep -Milliseconds 260
    $strip = (One (Elements $root $copy.Id 'Filmstrip' $null) 'Filmstrip').Current.BoundingRectangle
    $cellsY = [int]($strip.Y + $strip.Height * 38 / 60)
    $fromTrimX = [int]($strip.X + 4)
    $toTrimX = [int]($strip.X + $strip.Width * 0.22)
    [ImageStashDemo.DemoDesk]::GlideTo($fromTrimX, $cellsY, 280)
    [ImageStashDemo.DemoDesk]::SmoothDrag($fromTrimX, $cellsY, $toTrimX, $cellsY, 480)
    Start-Sleep -Milliseconds 340

    # Add a bold Meme caption "SHIP IT" over the animated GIF.
    $textBtn = One (Elements $root $copy.Id 'Text' $buttonType) 'Text tool'
    GlideAndClick $textBtn $recorder 290
    Start-Sleep -Milliseconds 260
    $backRect = (One (Elements $root $copy.Id 'Back' $buttonType) 'editor Back').Current.BoundingRectangle
    $stripRect = (One (Elements $root $copy.Id 'Filmstrip' $null) 'Filmstrip').Current.BoundingRectangle
    $wholeRect = $root.Current.BoundingRectangle
    $picX = [int]($wholeRect.X + $wholeRect.Width / 2)
    $picY = [int](($backRect.Bottom + $stripRect.Top) / 2)
    [ImageStashDemo.DemoDesk]::GlideTo($picX, $picY, 280)
    $recorder.RecordClick($picX, $picY, 'click')
    [ImageStashDemo.DemoDesk]::Click($picX, $picY)
    Need (WaitFor { (Elements $root $copy.Id 'Text' $editType).Count -eq 1 } 4000) 'clicking the picture did not open the Meme text box'
    TypeSlow 'ship it' 155
    Start-Sleep -Milliseconds 820

    # Save with Ctrl+S and pause capture while ImageStash renders the edited GIF.
    $null = [ImageStashDemo.DemoDesk]::Press([uint16[]]@(0x11, 0x53))
    $recorder.Pause()
    Need (WaitFor { (Elements $root $copy.Id 'Crop' $buttonType).Count -eq 0 } 15000) 'Ctrl+S did not finish saving and close the editor'

    # Unpin and hide ImageStash so Beat 6 summons a clean flyout over Team Chat.
    $root = StashRoot
    if ((Elements $root $copy.Id 'Unpin' $buttonType).Count -eq 1) {
        $unpin = One (Elements $root $copy.Id 'Unpin' $buttonType) 'Unpin'
        $ub = $unpin.Current.BoundingRectangle
        [ImageStashDemo.DemoDesk]::Click([int]($ub.X + $ub.Width / 2), [int]($ub.Y + $ub.Height / 2))
        Need (WaitFor { (StashState) -eq 'flyout' } 4000) 'Unpin did not return to flyout mode'
    }
    $null = [ImageStashDemo.DemoDesk]::Press([uint16[]]@(0x1B))
    Need (WaitFor { (StashState) -eq '' } 4000) 'Esc did not hide flyout before Team Chat'
    Write-Host 'captured beat 5 (edit)'

    # =========================================================================
    # BEAT 6: Payoff — Paste the new captioned GIF into dark Team Chat
    # =========================================================================
    $beat = 'paste2'
    $teamMarker = Join-Path $stageDir 'team.pasted'
    $team = StartStage $teamExe @('team', "$winX", "$winY", "$winW", "$winH", $scaleStr, $teamMarker) 'Team Chat'
    $teamHwnd = [ImageStashDemo.DemoDesk]::Titled($team.Id, 'Team Chat')
    [ImageStashDemo.DemoDesk]::RaiseWindow($backdropHwnd)
    [ImageStashDemo.DemoDesk]::RaiseWindow($teamHwnd)
    Start-Sleep -Milliseconds 150
    $teamFrame = [ImageStashDemo.DemoDesk]::FrameRect($teamHwnd)
    [ImageStashDemo.DemoDesk]::Click([int](($teamFrame[0] + $teamFrame[2]) / 2), $teamFrame[1] + [int](14 * $scale))
    Need (WaitFor { [ImageStashDemo.DemoDesk]::Foreground() -eq $teamHwnd } 5000) 'Team Chat did not come to front'
    Need (WaitFor { $null -ne [ImageStashDemo.DemoDesk]::Caret($teamHwnd) } 3000) 'Team Chat composer has no caret'
    [ImageStashDemo.DemoDesk]::MovePointer([int]($stageX + 460 * $scale), [int]($stageY + 340 * $scale))

    $recorder.SetCue('paste2', [string[]]@('Ctrl', 'Alt', 'Space'), 'Works in any chat app · 100% local', $true, $true)
    $recorder.Resume()
    # Give viewers a clear moment to take in the dark Team Chat scene before opening ImageStash.
    Start-Sleep -Milliseconds 1200

    SummonFlyoutOver $teamHwnd 'Team Chat'
    $root = StashRoot
    Need (WaitFor { (Footer $root) -like "*Paste into Team Chat*" } 4000) "footer did not name Team Chat: '$(Footer $root)'"
    Start-Sleep -Milliseconds 360

    TypeSlow 'hype' 165
    Need (WaitFor { ((SearchText $root) -eq 'hype') -and ((Counted $root) -like '1 item*') } 4000) 'typing "hype" did not narrow to our tagged rocket GIF'
    Start-Sleep -Milliseconds 380

    $tile2 = FirstTileCenter $root $scale
    [ImageStashDemo.DemoDesk]::GlideTo($tile2[0], $tile2[1], 380)
    Start-Sleep -Milliseconds 110
    $recorder.RecordClick($tile2[0], $tile2[1], 'double')
    [ImageStashDemo.DemoDesk]::DoubleClick($tile2[0], $tile2[1])

    Need (WaitFor { ((StashState) -eq '') -and (Test-Path -LiteralPath $teamMarker) } 6000) 'double-click did not paste the captioned GIF into Team Chat'

    # Keep compress_idle=false so the freshly pasted animated rocket GIF visibly plays live inside Team Chat.
    $recorder.SetCompressIdle($false)
    Start-Sleep -Milliseconds 2200
    $recorder.Pause()
    Write-Host 'captured beat 6 (paste2)'

    $beat = 'rendering'
    $frameCount = $recorder.StopAndWriteTimeline()
    Write-Host "captured $frameCount raw frames into $captureDir"
}
catch {
    $failure = "beat '$beat' failed: $($_.Exception.Message)"
}
finally {
    if ($recorder) { Tidy 'stop frame recorder' { $recorder.Dispose() } }
    Tidy 'put the mouse pointer back' { [ImageStashDemo.DemoDesk]::MovePointer($pointerBefore[0], $pointerBefore[1]) }
    Tidy 'stop stage windows' { foreach ($p in $stageProcs) { StopProc $p } }
    Tidy 'stop the published copy' {
        foreach ($process in @(Get-Process -Name ImageStash.Windows -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })) {
            Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
            $process.WaitForExit()
        }
    }
    Tidy 'put back the Run value ImageStash' {
        if ($null -ne $runBefore) { New-ItemProperty -Path $runKey -Name ImageStash -PropertyType $runBefore.Kind -Value $runBefore.Data -Force | Out-Null }
        else { Remove-ItemProperty -Path $runKey -Name ImageStash -ErrorAction SilentlyContinue }
    }
    if ($createdAppData) { Tidy "remove $appData" { RemoveFolder $appData } }
}

try {
    if (-not $failure) {
        Invoke-Renderer $captureDir $Output
        if ($SaveCapture) { Write-Host "kept raw capture at $SaveCapture (re-render anytime with -ReuseCapture)" }
    }
}
catch {
    $failure = "rendering failed: $($_.Exception.Message)"
}
finally {
    Tidy "remove $work" { RemoveFolder $work }
}

if ($failure) { Write-Host "make-demo-gif: $failure" }
foreach ($line in $untidy) { Write-Host "make-demo-gif: could not $line" }
if ($failure -or $untidy.Count -gt 0) { exit 1 }
exit 0
