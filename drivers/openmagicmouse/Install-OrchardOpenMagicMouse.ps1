# Installs the pinned OpenMagicMouse release for the Lightning Magic Mouse 2.
[CmdletBinding()]
param(
    [switch]$Check,
    [switch]$InstallAppleDriver,
    [switch]$AdoptExisting
)

$ErrorActionPreference = 'Stop'
$releaseUrl = 'https://github.com/haikieudng-cyber/OpenMagicMouse/releases/download/v2.2.0/OpenMagicMouse-win-x64.zip'
$releaseHash = 'cb28e5c3fffa15a01566b32b41441eadcfe311058d913168cbb69070539e4061'
$expectedDriver = '6.1.7700.0'
$serviceName = 'OpenMagicMouseService'
$taskName = 'OpenMagicMouseUI'
$installRoot = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'OpenMagicMouse'
$registryPath = 'HKLM:\SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters'
$bluetoothSettings = [ordered]@{ EtwLogSensitiveData = 1; EtwDropLargeEvents = 0; MaxEtwBytes = 4096 }

function Get-MagicMouse {
    Get-PnpDevice -PresentOnly -Class HIDClass | Where-Object {
        $_.InstanceId -match '^BTHENUM\\\{00001124-0000-1000-8000-00805F9B34FB\}_VID&0001004C_PID&0269\\'
    }
}

function Get-DriverVersion($mouse) {
    (Get-PnpDeviceProperty -InstanceId $mouse.InstanceId -KeyName DEVPKEY_Device_DriverVersion).Data
}

function Remove-InstallFolder {
    $resolved = (Resolve-Path -LiteralPath $installRoot).Path
    if ($resolved -ne (Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'OpenMagicMouse')) {
        throw "Unexpected install folder: $resolved"
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}

if (!$Check) {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Open Windows PowerShell as Administrator and run the same command again.'
    }
    if (![Environment]::Is64BitProcess) { throw 'Run this in 64-bit Windows PowerShell.' }
}

if ($AdoptExisting) {
    $stockPath = Join-Path $installRoot 'OpenMagicMouse.exe'
    $englishPath = Join-Path $installRoot 'EnglishUI\OpenMagicMouse.exe'
    $installedService = Get-CimInstance Win32_Service -Filter "Name='$serviceName'"
    if (!$installedService -or $installedService.PathName -ne ('"{0}" --service' -f $stockPath) -or
        !(Test-Path -LiteralPath $stockPath -PathType Leaf)) {
        throw 'The existing OpenMagicMouse background service does not match the supported installation.'
    }
    if ($installedService.State -ne 'Running') {
        Start-Service -Name $serviceName
    }
    $task = Get-ScheduledTask -TaskName $taskName -TaskPath '\' -ErrorAction SilentlyContinue
    if ($task -and ($task.Actions.Count -ne 1 -or
        $task.Actions[0].Execute -notin @($stockPath, $englishPath) -or $task.Actions[0].Arguments -ne '--tray')) {
        throw 'The existing OpenMagicMouse sign-in task has an unexpected command.'
    }
    $wasEnabled = $task -and $task.State -ne 'Disabled'
    try {
        if ($wasEnabled) {
            $null = Disable-ScheduledTask -InputObject $task
        }
        $session = (Get-Process -Id $PID).SessionId
        foreach ($process in Get-Process -Name OpenMagicMouse -ErrorAction SilentlyContinue) {
            if ($process.SessionId -eq $session -and $process.Path -in @($stockPath, $englishPath)) {
                if (!$process.HasExited) {
                    $process.Kill()
                    if (!$process.WaitForExit(5000)) {
                        throw 'The legacy OpenMagicMouse tray application did not exit.'
                    }
                }
            }
        }
        if ($task -and (Get-ScheduledTask -TaskName $taskName -TaskPath '\').State -ne 'Disabled') {
            throw 'The OpenMagicMouse sign-in task was not disabled.'
        }
    } catch {
        if ($wasEnabled) {
            Enable-ScheduledTask -InputObject $task -ErrorAction Continue | Out-Null
            Start-ScheduledTask -InputObject $task -ErrorAction Continue
        }
        throw
    }
    Write-Host 'The existing mouse service and settings are ready for Orchard.'
    return
}

$mice = @(Get-MagicMouse)
if ($mice.Count -ne 1) { throw 'Pair exactly one Lightning Magic Mouse 2 in Windows Bluetooth settings, then run this script again.' }
$driver = Get-DriverVersion $mice[0]
$service = Get-Service -Name $serviceName -ErrorAction SilentlyContinue

if ($Check) {
    [pscustomobject]@{
        MagicMouse = $mice[0].FriendlyName
        AppleDriverVersion = $driver
        ExpectedVersion = $expectedDriver
        Service = if ($service) { $service.Status } else { 'Not installed' }
        InstallDirectory = $installRoot
    }
    return
}

if ($driver -ne $expectedDriver -and !$InstallAppleDriver) {
    throw "Detected mouse driver $driver. Run again with -InstallAppleDriver to install the bundled Apple $expectedDriver package."
}
if ($service -or (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) -or (Test-Path -LiteralPath $installRoot)) {
    throw 'An OpenMagicMouse installation already exists. Use -Check to inspect it.'
}
if (Get-Process OpenMagicMouse -ErrorAction SilentlyContinue) {
    throw 'Exit the running OpenMagicMouse app or preview before installing.'
}

$key = Get-Item -LiteralPath $registryPath
$previousValues = @{}
foreach ($name in $bluetoothSettings.Keys) {
    if ($key.GetValueNames() -contains $name) {
        if ($key.GetValueKind($name) -ne [Microsoft.Win32.RegistryValueKind]::DWord) {
            throw "The Bluetooth registry value $name already exists with an unexpected type."
        }
        $previousValues[$name] = $key.GetValue($name)
    }
}
$key.Dispose()

$createdFolder = $false
$createdService = $false
$completed = $false
$changedValues = @()
try {
    $null = New-Item -ItemType Directory -Path $installRoot
    $createdFolder = $true
    $zip = Join-Path $installRoot 'release.zip'
    Write-Host 'Downloading stock OpenMagicMouse v2.2.0 from GitHub.'
    Invoke-WebRequest -UseBasicParsing -Uri $releaseUrl -OutFile $zip -TimeoutSec 120
    if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ine $releaseHash) {
        throw 'The download did not match the published v2.2.0 checksum.'
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    $driverPackage = Join-Path $installRoot 'AppleBootCampDriver'
    try {
        $app = $archive.Entries | Where-Object Name -eq 'OpenMagicMouse.exe' | Select-Object -First 1
        if (!$app) { throw 'OpenMagicMouse.exe was missing from the release.' }
        $prefix = $app.FullName.Substring(0, $app.FullName.Length - $app.Name.Length)
        foreach ($entry in $archive.Entries) {
            if ($entry.FullName -ne ($prefix + $entry.Name) -or $entry.Name -notmatch '^[\w.-]+\.(dll|exe|json)$') { continue }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $installRoot $entry.Name), $false)
        }

        if ($driver -ne $expectedDriver) {
            $null = New-Item -ItemType Directory -Path $driverPackage
            foreach ($file in 'AppleWirelessMouse.inf','AppleWirelessMouse.cat','AppleWirelessMouse.sys') {
                $entry = $archive.Entries | Where-Object FullName -eq ($prefix + 'AppleBootCampDriver/' + $file) | Select-Object -First 1
                if (!$entry) { throw "The Apple driver package is missing $file." }
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $driverPackage $file), $false)
            }
        }
    } finally {
        $archive.Dispose()
    }
    Remove-Item -LiteralPath $zip

    if ($driver -ne $expectedDriver) {
        Write-Host "Installing the bundled Apple $expectedDriver driver through Windows Plug and Play."
        & pnputil.exe /add-driver (Join-Path $driverPackage 'AppleWirelessMouse.inf') /install
        $driverResult = $LASTEXITCODE
        if ($driverResult -eq 3010) { Write-Host 'Windows needs a restart to finish installing the Apple driver. Restart and rerun setup.'; exit 3010 }
        if ($driverResult -ne 0) { throw "The Apple driver installation reported exit code $driverResult." }
        $mouseAfterInstall = @(Get-MagicMouse)
        if ($mouseAfterInstall.Count -ne 1 -or (Get-DriverVersion $mouseAfterInstall[0]) -ne $expectedDriver) {
            throw "Windows did not bind Apple driver $expectedDriver. Check the paired mouse in Device Manager."
        }
    } else {
        Write-Host "Using the existing Apple $expectedDriver driver."
    }

    $exe = Join-Path $installRoot 'OpenMagicMouse.exe'

    foreach ($name in $bluetoothSettings.Keys) {
        if ($previousValues.ContainsKey($name) -and $previousValues[$name] -eq $bluetoothSettings[$name]) { continue }
        $null = New-ItemProperty -LiteralPath $registryPath -Name $name -PropertyType DWord -Value $bluetoothSettings[$name] -Force
        $changedValues += $name
    }

    $null = New-Service -Name $serviceName -BinaryPathName ('"{0}" --service' -f $exe) -StartupType Automatic -DisplayName 'OpenMagicMouse Multi-Touch Service'
    $createdService = $true
    @{ Version = 1; BluetoothBefore = $previousValues } | ConvertTo-Json |
        Set-Content -LiteralPath (Join-Path $installRoot 'install-state.json') -Encoding UTF8
    $completed = $true
    Write-Host 'Installed. Save your work and restart Windows once. Orchard will use the background mouse service.'
} finally {
    if (!$completed) {
        if ($createdService) { & sc.exe delete $serviceName }
        foreach ($name in $changedValues) {
            if ($previousValues.ContainsKey($name)) {
                Set-ItemProperty -LiteralPath $registryPath -Name $name -Value $previousValues[$name] -ErrorAction Continue
            } else {
                Remove-ItemProperty -LiteralPath $registryPath -Name $name -ErrorAction Continue
            }
        }
        if ($createdFolder) { Remove-InstallFolder }
    }
}
