<#
Quiet update test on a clean Windows machine: install an older Orchard release with its Setup, wait for the running app
to find, download and check the newest release, press "Restart to update" on its card, and check that the new version
starts by itself and that Settings, Apps shows it. Screenshots and the app's log go to -Out.

Needs an interactive desktop (GitHub's Windows runners have one). Uses the GitHub CLI with GH_TOKEN to download the old
release. The app itself checks GitHub anonymously, as on any PC.
#>
param(
    [string]$From = 'v0.4.0',
    [string]$Expect = '0.5.0',
    [string]$Out = (Join-Path $env:RUNNER_TEMP 'shots'),
    [int]$CardTimeoutMinutes = 75
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing, System.Windows.Forms, UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class OrchardTestInput
{
    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)]
    struct INPUT { public uint type; public MOUSEINPUT mi; }
    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);

    // What Windows says about showing notifications now (5 = accepts them, 6 = quiet time after a first sign-in).
    public static int NotificationState() { int s; return SHQueryUserNotificationState(out s) == 0 ? s : -1; }

    // A one pixel mouse move and back: someone is at the PC, so Orchard offers the card instead of updating on its own.
    public static uint Nudge()
    {
        var a = new INPUT[2];
        a[0].mi.dx = 1; a[0].mi.dwFlags = 1;
        a[1].mi.dx = -1; a[1].mi.dwFlags = 1;
        return SendInput(2, a, Marshal.SizeOf(typeof(INPUT)));
    }

    public static uint IdleMs()
    {
        var l = new LASTINPUTINFO { cbSize = 8 };
        GetLastInputInfo(ref l);
        return (uint)Environment.TickCount - l.dwTime;
    }
}
'@
[void][OrchardTestInput]::SetProcessDPIAware()

$A = [System.Windows.Automation.AutomationElement]
$T = [System.Windows.Automation.TreeScope]
New-Item -ItemType Directory -Force $Out | Out-Null
$results = [ordered]@{}
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\Orchard'
$exe = Join-Path $installDir 'Orchard.exe'
$log = Join-Path $env:LOCALAPPDATA 'Orchard\logs\orchard.log'

function Say([string]$text) { Write-Host ("[{0:HH:mm:ss}] {1}" -f (Get-Date), $text) }

function Shot([string]$name) {
    $b = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.Left, $b.Top, 0, 0, $bmp.Size)
    $path = Join-Path $Out "$name.png"
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    Say "shot $name.png"
}

function Find-Named([string]$name, $scope = $T::Children, $root = $A::RootElement) {
    $root.FindFirst($scope, (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $name)))
}

function Orchard-Processes { @(Get-Process Orchard -ErrorAction SilentlyContinue) }

function Uninstall-Entry {
    Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' |
        ForEach-Object { Get-ItemProperty $_.PSPath } |
        Where-Object { $_.DisplayName -eq 'Orchard' } | Select-Object -First 1
}

trap {
    Say "stopped: $($_.Exception.Message)"
    try { Shot 'error' } catch { }
    if (Test-Path $log) { Copy-Item $log $Out -ErrorAction SilentlyContinue; Get-Content $log -Tail 60 | ForEach-Object { Write-Host $_ } }
    $results | ConvertTo-Json | Set-Content (Join-Path $Out 'results.json')
    exit 1
}

try { Set-DisplayResolution -Width 1920 -Height 1080 -Force -ErrorAction Stop; Say 'display 1920x1080' } catch { Say "display stays as it is: $($_.Exception.Message)" }

# 1. The old release's Setup, checked against the release's own checksum file.
$dl = Join-Path $env:RUNNER_TEMP 'old-release'
New-Item -ItemType Directory -Force $dl | Out-Null
gh release download $From --repo jiaweing/orchard --pattern 'Orchard-Setup.exe' --pattern 'SHA256SUMS.txt' --dir $dl --clobber
if ($LASTEXITCODE -ne 0) { throw "could not download $From" }
$setup = Join-Path $dl 'Orchard-Setup.exe'
$lines = @(Get-Content (Join-Path $dl 'SHA256SUMS.txt') | Where-Object { $_ -match '^[0-9a-f]{64}\s+\*?(.*[/\\])?Orchard-Setup\.exe\s*$' })
# A missing or repeated line is a failure, never a skipped check.
if ($lines.Count -ne 1) { throw "SHA256SUMS.txt for $From has $($lines.Count) lines for Orchard-Setup.exe, expected 1" }
$want = $lines[0].Substring(0, 64)
$have = (Get-FileHash $setup -Algorithm SHA256).Hash
if ($want -ne $have) { throw "Orchard-Setup.exe for $From does not match SHA256SUMS.txt" }
Unblock-File $setup
Say "installing $From with Setup ($have)"
$sw = [System.Diagnostics.Stopwatch]::StartNew()
# Not -Wait: in PowerShell 7 it also waits for everything Setup starts, and Setup leaves Orchard running.
$p = Start-Process $setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$Out\setup-$From.log" -PassThru
if (-not $p.WaitForExit(180000)) { throw 'Setup did not finish within 3 minutes' }
Say "Setup exit $($p.ExitCode) after $([int]$sw.Elapsed.TotalSeconds) s"
if ($p.ExitCode -ne 0) { throw "Setup failed with exit code $($p.ExitCode)" }
$oldVersion = (Get-Item $exe).VersionInfo.ProductVersion
Say "installed Orchard.exe $oldVersion, Apps entry $((Uninstall-Entry).DisplayVersion)"
$results['old version installed'] = "$oldVersion" -like ($From.TrimStart('v') + '*')

# 2. Orchard running from the install folder, as after Setup (start it if Setup's Open Orchard did not).
Start-Sleep 5
if (-not (Orchard-Processes)) { Start-Process $exe -ArgumentList '--background'; Start-Sleep 5 }
$old = Orchard-Processes | Select-Object -First 1
if (-not $old) { throw 'Orchard did not start after Setup' }
Say "running pid $($old.Id), first update check in about 2 minutes"
Get-Process | Where-Object { $_.MainWindowTitle -match 'Orchard' } | ForEach-Object { Say "window: $($_.MainWindowTitle)" }

# 3. Wait for the card, keeping the PC "in use" so Orchard asks instead of updating while idle. Orchard holds the card
# while Windows holds notifications (full screen, presentation, or quiet time: the first hour after a new account's
# first sign-in, which a fresh test machine always is in), so the wait covers that hour.
$deadline = (Get-Date).AddMinutes($CardTimeoutMinutes)
$card = $null
$lastState = $null
while ((Get-Date) -lt $deadline) {
    [void][OrchardTestInput]::Nudge()
    $state = [OrchardTestInput]::NotificationState()
    if ($state -ne $lastState) { Say "Windows notification state $state"; $lastState = $state }
    $card = Find-Named 'Orchard update ready'
    if ($card) { break }
    if (-not (Orchard-Processes | Where-Object Id -eq $old.Id)) { Say 'the old copy exited before the card showed'; break }
    Start-Sleep 3
}
$results['update card shown'] = [bool]$card
$results['Windows notification state when the card showed'] = "$lastState"

if (-not $card) {
    Shot '1-no-card'
    throw "no update card within $CardTimeoutMinutes minutes"
}
Start-Sleep 2
Say "card found (idle $([OrchardTestInput]::IdleMs()) ms)"
Shot '1-update-card'
$title = $card.FindAll($T::Descendants, [System.Windows.Automation.Condition]::TrueCondition) |
    ForEach-Object { $_.Current.Name } | Where-Object { $_ -like 'Version *' } | Select-Object -First 1
Say "card says: $title"
$results['card offers expected version'] = "$title" -eq "Version $Expect is ready"

# 4. Restart to update.
$button = Find-Named 'Restart to update' $T::Descendants $card
if (-not $button) { throw 'no Restart to update button on the card' }
# Every process start from before the press on, even one that lasts a split second (Windows' process start trace,
# which needs an administrator, as on the test runners). Polling alone can miss a Setup that starts and exits between
# two looks.
$traceOn = $false
try {
    Register-CimIndicationEvent -ClassName Win32_ProcessStartTrace -SourceIdentifier OrchardProcessStart -ErrorAction Stop
    $traceOn = $true
} catch { Say "process start trace unavailable: $($_.Exception.Message)" }
$clicked = Get-Date
$button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
Say 'pressed Restart to update'
Start-Sleep -Milliseconds 400
Shot '2-restart'

# 5. The new version starts by itself: a new Orchard process from the same exe path, at the new version, old one gone.
# Quiet means no Setup or uninstaller window and no administrator prompt (consent.exe) at any point of the swap.
$installers = [System.Collections.Generic.HashSet[string]]::new()
function Note-Installers {
    foreach ($p in Get-Process) {
        if ($p.ProcessName -notmatch '(?i)^(orchard-setup|unins\d+|consent|msiexec)') { continue }
        try { if ($p.StartTime -lt $clicked.AddSeconds(-2)) { continue } } catch { }
        [void]$installers.Add("$($p.ProcessName) '$($p.MainWindowTitle)'")
    }
}
$new = $null
$deadline = (Get-Date).AddSeconds(90)
while ((Get-Date) -lt $deadline) {
    Note-Installers
    $new = Orchard-Processes | Where-Object { $_.Id -ne $old.Id -and $_.StartTime -ge $clicked.AddSeconds(-2) } | Select-Object -First 1
    if ($new -and -not (Orchard-Processes | Where-Object Id -eq $old.Id)) { break }
    Start-Sleep -Milliseconds 500
}
$elapsed = if ($new) { [math]::Round(($new.StartTime - $clicked).TotalSeconds, 1) } else { $null }
foreach ($i in 1..8) { Note-Installers; Start-Sleep -Milliseconds 500 }
if ($traceOn) {
    foreach ($e in @(Get-Event -SourceIdentifier OrchardProcessStart -ErrorAction SilentlyContinue)) {
        $name = "$($e.SourceEventArgs.NewEvent.ProcessName)"
        if ($name -match '(?i)^(orchard-setup|unins\d+|consent|msiexec)(\.exe)?$') { [void]$installers.Add("$name (start trace)") }
        Remove-Event -EventIdentifier $e.EventIdentifier
    }
    Unregister-Event -SourceIdentifier OrchardProcessStart
}
$results['process start trace watched the update'] = $traceOn
Say "installer or admin prompt processes during the update: $(if ($installers.Count) { $installers -join ', ' } else { 'none' })"
$results['no Setup window or admin prompt during the update'] = $installers.Count -eq 0
Shot '3-after-restart'
$newVersion = (Get-Item $exe).VersionInfo.ProductVersion
$running = Orchard-Processes
$results['old copy exited'] = -not ($running | Where-Object Id -eq $old.Id)
$results['new copy started by itself'] = [bool]$new -and [bool]($running | Where-Object Id -eq $new.Id)
$results['Orchard.exe is the expected version'] = "$newVersion" -like "$Expect*"
$results['one Orchard running'] = $running.Count -eq 1
Say "new pid $($new.Id) started $elapsed s after the press, Orchard.exe $newVersion, $($running.Count) running"

# 6. Settings, Apps shows the new version (the Setup entry the updater keeps current).
$entry = Uninstall-Entry
$results['Apps entry shows expected version'] = $entry.DisplayVersion -eq $Expect
Say "Apps entry: $($entry.DisplayName) $($entry.DisplayVersion)"

# 7. Screens of the running new version: its About page, and Apps.
Start-Process $exe   # a second start asks the running copy to open its settings window
$win = $null
$byPid = New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, [int]$new.Id)
foreach ($i in 1..30) {
    $win = $A::RootElement.FindAll($T::Children, $byPid) | Where-Object { $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::Window -and $_.Current.Name -like 'Orchard*' -and $_.Current.BoundingRectangle.Width -gt 400 } | Select-Object -First 1
    if ($win) { break }
    Start-Sleep 1
}
Say "settings window: $($win.Current.Name)"
if ($win) {
    $about = Find-Named 'About' $T::Descendants $win
    if ($about) {
        foreach ($pat in [System.Windows.Automation.SelectionItemPattern]::Pattern, [System.Windows.Automation.InvokePattern]::Pattern) {
            $o = $null
            if ($about.TryGetCurrentPattern($pat, [ref]$o)) { if ($o -is [System.Windows.Automation.SelectionItemPattern]) { $o.Select() } else { $o.Invoke() }; break }
        }
    }
    Start-Sleep 2
    Shot '4-running-about'
    $versionText = $win.FindAll($T::Descendants, [System.Windows.Automation.Condition]::TrueCondition) |
        ForEach-Object { $_.Current.Name } | Where-Object { $_ -match "\b$([regex]::Escape($Expect))\b" } | Select-Object -First 1
    Say "About page: $versionText"
    $results['About page shows expected version'] = [bool]$versionText
    $win.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
} else {
    Say 'settings window did not open'
    $results['About page shows expected version'] = $false
}

# Type into a search box the way a person would, so the list filters (setting the value alone does not filter it).
function Type-Into($box, [string]$text) {
    $box.SetFocus()
    Start-Sleep -Milliseconds 300
    [System.Windows.Forms.SendKeys]::SendWait($text)
    Start-Sleep 3
}

Start-Process 'ms-settings:appsfeatures'
Start-Sleep 6
$settings = Find-Named 'Settings'
if ($settings) {
    $edit = New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)
    $search = $settings.FindAll($T::Descendants, $edit) | Where-Object { $_.Current.Name -like 'Search apps*' } | Select-Object -First 1
    if ($search) { Type-Into $search 'Orchard' } else { Say 'Apps page: no Search apps box' }
    $shown = $settings.FindAll($T::Descendants, [System.Windows.Automation.Condition]::TrueCondition) |
        ForEach-Object { $_.Current.Name } | Where-Object { $_ -match "^Orchard$|\b$([regex]::Escape($Expect))\b" } | Select-Object -Unique
    Say "Apps page shows: $($shown -join ' / ')"
}
Shot '5-apps'
Stop-Process -Name SystemSettings -ErrorAction SilentlyContinue

Start-Process control.exe 'appwiz.cpl'
Start-Sleep 5
$cpl = Find-Named 'Programs and Features'
if ($cpl) {
    $search = Find-Named 'Search Box' $T::Descendants $cpl
    if (-not $search) {
        $edit = New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)
        $search = $cpl.FindAll($T::Descendants, $edit) | Where-Object { $_.Current.Name -like 'Search*' } | Select-Object -First 1
    }
    if ($search) { Type-Into $search 'Orchard' } else { Say 'Programs and Features: no search box' }
}
Shot '6-programs-and-features'
Get-Process | Where-Object { $_.MainWindowTitle -like '*Programs and Features*' -or $_.MainWindowTitle -like '*Search Results*' } | Stop-Process -ErrorAction SilentlyContinue

# 8. The running new version's settings window in dark and light (Windows 11: solid in dark, Mica in light).
Add-Type -Namespace OrchardTest -Name Broadcast -MemberDefinition @'
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, string l, uint flags, uint timeout, out IntPtr result);
'@
$personalize = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
if (-not (Test-Path $personalize)) { New-Item $personalize | Out-Null }
foreach ($mode in 'dark', 'light') {
    Set-ItemProperty $personalize AppsUseLightTheme ([int]($mode -eq 'light')) -Type DWord
    Set-ItemProperty $personalize SystemUsesLightTheme ([int]($mode -eq 'light')) -Type DWord
    $r = [IntPtr]::Zero
    [void][OrchardTest.Broadcast]::SendMessageTimeout([IntPtr]0xffff, 0x001A, [IntPtr]::Zero, 'ImmersiveColorSet', 2, 3000, [ref]$r)
    Start-Sleep 2
    Start-Process $exe
    Start-Sleep 4
    Shot "7-running-$mode"
}

Say '--- orchard.log (update lines)'
if (Test-Path $log) { Copy-Item $log $Out; Get-Content $log | Where-Object { $_ -match 'Update|update' } | ForEach-Object { Write-Host $_ } }

Say '--- results'
$failed = 0
foreach ($k in $results.Keys) {
    $ok = [bool]$results[$k]
    if (-not $ok) { $failed++ }
    Write-Host ("{0}  {1}" -f ($(if ($ok) { 'PASS' } else { 'FAIL' })), $k)
}
$results | ConvertTo-Json | Set-Content (Join-Path $Out 'results.json')
if ($failed) { exit 1 }
