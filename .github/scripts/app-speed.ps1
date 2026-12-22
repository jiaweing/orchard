<#
Start time, memory and idle work of Orchard.exe, for the latest release and for this commit built in a few ways.
Runs on a GitHub Windows runner (it needs a desktop). Never run it on a PC where Orchard is in use: it starts and
closes the app many times.

Start: from launching the exe to the tray part being ready (--background, as at sign-in) and to the Settings window
showing (started by hand). The middle of -Starts tries; the very first try of each exe is listed on its own.
Idle: 30 s after a background start, then CPU time over the next 60 s.
#>
param([int]$Starts = 7, [string]$Out = (Join-Path $env:RUNNER_TEMP 'app-speed'))

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Out | Out-Null

$builds = [ordered]@{
    'main, as released'         = @()
    'compressed + R2R'          = @('-p:PublishReadyToRun=true')
    'not compressed'            = @('-p:EnableCompressionInSingleFile=false')
    'not compressed + R2R'      = @('-p:EnableCompressionInSingleFile=false', '-p:PublishReadyToRun=true')
    'the same, one GC thread'   = @('-p:EnableCompressionInSingleFile=false', '-p:PublishReadyToRun=true', '-p:ConcurrentGarbageCollection=false')
}

$apps = [ordered]@{}
$rel = Join-Path $Out 'release'
New-Item -ItemType Directory -Force $rel | Out-Null
$tag = gh release view --repo $env:GITHUB_REPOSITORY --json tagName -q .tagName
gh release download $tag --repo $env:GITHUB_REPOSITORY --pattern '*win-x64.zip' --dir $rel --clobber
if ($LASTEXITCODE -ne 0) { throw 'could not download the latest release' }
Expand-Archive (Get-ChildItem $rel -Filter '*.zip')[0].FullName "$rel/app" -Force
$apps["release $tag"] = "$rel/app/Orchard.exe"
$n = 0
foreach ($name in $builds.Keys) {
    $n++
    $dir = Join-Path $Out "build$n"
    dotnet publish src/Orchard/Orchard.csproj -c Release -r win-x64 -o $dir --nologo -v quiet @($builds[$name])
    if ($LASTEXITCODE -ne 0) { throw "publish failed: $name" }
    # The next build must not reuse this one's files
    Remove-Item src/Orchard/obj, src/Orchard/bin -Recurse -Force -ErrorAction SilentlyContinue
    $apps[$name] = "$dir/Orchard.exe"
}

function Stop-Orchard($p) {
    $quit = $null
    if ([Threading.EventWaitHandle]::TryOpenExisting('Local\Orchard.Quit', [ref]$quit)) { [void]$quit.Set(); $quit.Dispose() }
    if (-not $p.WaitForExit(15000)) { Write-Host '  did not close by itself'; $p.Kill(); $p.WaitForExit() }
}

function Start-Orchard([string]$exe, [bool]$background) {
    $psi = [Diagnostics.ProcessStartInfo]::new($exe)
    $psi.UseShellExecute = $false
    if ($background) { $psi.Arguments = '--background' }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = [Diagnostics.Process]::Start($psi)
    while ($sw.ElapsedMilliseconds -lt 60000) {
        if ($p.HasExited) { throw "$exe closed at start with $($p.ExitCode)" }
        if ($background) {
            $ready = $null
            if ([Threading.EventWaitHandle]::TryOpenExisting('Local\Orchard.ShowSettings', [ref]$ready)) {
                $ready.Dispose()
                [void]$p.WaitForInputIdle(10000)
                break
            }
        } else {
            $p.Refresh()
            if ($p.MainWindowHandle -ne 0) { [void]$p.WaitForInputIdle(10000); break }
        }
        [Threading.Thread]::Sleep(5)
    }
    @{ Process = $p; Ms = $sw.ElapsedMilliseconds }
}

function Middle($list) { $s = @($list | Sort-Object); $s[[int][math]::Floor($s.Count / 2)] }

$tray = @{}; $window = @{}
foreach ($name in $apps.Keys) {
    $tray[$name] = @(); $window[$name] = @()
    $p = Start-Process $apps[$name] -ArgumentList '--self-check' -PassThru
    if (-not $p.WaitForExit(60000) -or $p.ExitCode -ne 0) { throw "self-check failed: $name" }
}
# Taking turns, so a slow minute of the machine falls on every build
for ($i = 0; $i -lt $Starts; $i++) {
    foreach ($name in $apps.Keys) {
        $r = Start-Orchard $apps[$name] $true; $tray[$name] += $r.Ms; Start-Sleep -Milliseconds 1500; Stop-Orchard $r.Process
        $r = Start-Orchard $apps[$name] $false; $window[$name] += $r.Ms; Start-Sleep -Milliseconds 1500; Stop-Orchard $r.Process
    }
}

$rows = foreach ($name in $apps.Keys) {
    $p = (Start-Orchard $apps[$name] $true).Process
    Start-Sleep 30
    $p.Refresh(); $cpu = $p.TotalProcessorTime.TotalMilliseconds
    Start-Sleep 60
    $p.Refresh()
    $exe = Get-Item $apps[$name]
    $zip = Join-Path $Out 'size.zip'
    Compress-Archive $exe.FullName $zip -CompressionLevel Optimal -Force
    [pscustomobject]@{
        Build = $name
        TrayMs = Middle $tray[$name]; WindowMs = Middle $window[$name]
        FirstTrayMs = $tray[$name][0]
        WorkingSetMB = [math]::Round($p.WorkingSet64 / 1MB); PrivateMB = [math]::Round($p.PrivateMemorySize64 / 1MB)
        StartCpuMs = [math]::Round($cpu); IdleCpuMsPerMinute = [math]::Round($p.TotalProcessorTime.TotalMilliseconds - $cpu)
        Threads = $p.Threads.Count; Handles = $p.HandleCount
        ExeMB = [math]::Round($exe.Length / 1MB, 1); ZipMB = [math]::Round((Get-Item $zip).Length / 1MB, 1)
    }
    Stop-Orchard $p
}
$rows | ConvertTo-Json | Set-Content (Join-Path $Out 'results.json')
$rows | Format-Table -AutoSize | Out-String -Width 220 | Write-Host
$md = @('| Build | Tray ready | Settings showing | First tray start | Working set | Private memory | CPU to start and settle | Idle CPU per minute | Threads | Handles | Exe | Zipped |', '|---|---|---|---|---|---|---|---|---|---|---|---|')
$md += $rows | ForEach-Object { "| $($_.Build) | $($_.TrayMs) ms | $($_.WindowMs) ms | $($_.FirstTrayMs) ms | $($_.WorkingSetMB) MB | $($_.PrivateMB) MB | $($_.StartCpuMs) ms | $($_.IdleCpuMsPerMinute) ms | $($_.Threads) | $($_.Handles) | $($_.ExeMB) MB | $($_.ZipMB) MB |" }
$md | Set-Content (Join-Path $Out 'summary.md')
if ($env:GITHUB_STEP_SUMMARY) { $md | Add-Content $env:GITHUB_STEP_SUMMARY }
