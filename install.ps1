<#
.SYNOPSIS
    Installs VoiceDictation for the current user.

.DESCRIPTION
    Copies the application into %LOCALAPPDATA%\Programs\VoiceDictation, adds a Start
    menu entry, and registers it in Add/Remove Programs so it can be uninstalled the
    ordinary way.

    Per-user on purpose: no administrator rights, no UAC prompt, and nothing written
    outside the user's own profile. A machine-wide install would need an MSI and an
    elevated prompt to achieve nothing this app needs.

    The standalone exe still works on its own - this only makes it a properly
    installed application rather than a file in a build folder.

    Settings and the Groq key are preserved across upgrades: if the install
    directory already has them, they are left exactly as they are.

.PARAMETER Source
    Folder holding the built application. Defaults to the publish output beside this
    script, so it works straight from a build or from an extracted release.

.PARAMETER Silent
    No prompts and no summary. For unattended installs.

.PARAMETER Uninstall
    Removes the application, its shortcuts and its registry entry.

.PARAMETER NoShortcut
    Skip the Start menu entry.

.PARAMETER Desktop
    Also put a shortcut on the Desktop.

.PARAMETER Startup
    Launch VoiceDictation when the user signs in.

.PARAMETER KeepData
    With -Uninstall, keep settings, logs and the Groq key.

.EXAMPLE
    .\install.ps1
    Installs, with a Start menu entry.

.EXAMPLE
    .\install.ps1 -Silent -Startup
    Unattended install that also runs at sign-in.

.EXAMPLE
    .\install.ps1 -Uninstall
    Removes it again.
#>
[CmdletBinding()]
param(
    [string] $Source,
    [switch] $Silent,
    [switch] $Uninstall,
    [switch] $NoShortcut,
    [switch] $Desktop,
    [switch] $Startup,
    [switch] $KeepData
)

$ErrorActionPreference = 'Stop'

$AppName     = 'VoiceDictation'
$DisplayName = 'Voice Dictation'
$Publisher   = 'Grant Rogers'
$ExeName     = 'VoiceDictation.exe'

$InstallDir  = Join-Path $env:LOCALAPPDATA "Programs\$AppName"
$StartMenu   = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
$Shortcut    = Join-Path $StartMenu "$DisplayName.lnk"
$DesktopLnk  = Join-Path ([Environment]::GetFolderPath('Desktop')) "$DisplayName.lnk"
$UninstKey   = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$AppName"
$RunKey      = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

# Files that belong to the USER, not to the build. Never overwritten on upgrade and,
# unless -KeepData is dropped, never destroyed on uninstall.
$UserData = @('settings.json', 'groq_key.txt', 'voice-dictation.log')

function Write-Step([string] $Message) {
    if (-not $Silent) { Write-Host $Message }
}

function Stop-App {
    $running = Get-Process -Name $AppName -ErrorAction SilentlyContinue
    if (-not $running) { return }
    Write-Step 'Closing the running copy...'
    # The single-instance mutex means a second copy exits silently, and the running
    # exe locks the file we are about to overwrite.
    $running | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 600
}

function New-Shortcut([string] $Path, [string] $Target) {
    $shell = New-Object -ComObject WScript.Shell
    try {
        $lnk = $shell.CreateShortcut($Path)
        $lnk.TargetPath       = $Target
        $lnk.WorkingDirectory = Split-Path $Target -Parent
        $lnk.Description      = 'Dictate anywhere with Win+\'
        $lnk.IconLocation     = "$Target,0"
        $lnk.Save()
    }
    finally {
        [void][Runtime.InteropServices.Marshal]::ReleaseComObject($shell)
    }
}

# --------------------------------------------------------------------- uninstall

if ($Uninstall) {
    Stop-App

    foreach ($lnk in @($Shortcut, $DesktopLnk)) {
        if (Test-Path -LiteralPath $lnk) {
            Remove-Item -LiteralPath $lnk -Force -ErrorAction SilentlyContinue
            Write-Step "Removed $(Split-Path $lnk -Leaf)"
        }
    }

    try { Remove-ItemProperty -Path $RunKey -Name $AppName -ErrorAction Stop; Write-Step 'Removed sign-in entry' } catch {}
    if (Test-Path $UninstKey) { Remove-Item $UninstKey -Recurse -Force -ErrorAction SilentlyContinue }

    if (Test-Path -LiteralPath $InstallDir) {
        if ($KeepData) {
            # Remove everything the installer put there, leave what the user owns.
            Get-ChildItem -LiteralPath $InstallDir -Force |
                Where-Object { $UserData -notcontains $_.Name } |
                Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
            Write-Step "Removed the application; kept your settings in $InstallDir"
        }
        else {
            Remove-Item -LiteralPath $InstallDir -Recurse -Force -ErrorAction SilentlyContinue
            Write-Step "Removed $InstallDir"
        }
    }

    if (-not $Silent) { Write-Host "`n$DisplayName has been uninstalled." -ForegroundColor Green }
    return
}

# ----------------------------------------------------------------------- install

if (-not $Source) {
    $here = Split-Path -Parent $MyInvocation.MyCommand.Path
    foreach ($candidate in @(
        (Join-Path $here 'bin\Release\net8.0-windows\win-x64\publish'),
        (Join-Path $here 'app'),
        $here)) {
        if (Test-Path -LiteralPath (Join-Path $candidate $ExeName)) { $Source = $candidate; break }
    }
}

if (-not $Source -or -not (Test-Path -LiteralPath (Join-Path $Source $ExeName))) {
    throw "Could not find $ExeName. Build it first, or pass -Source <folder>."
}

$Source = (Resolve-Path -LiteralPath $Source).Path
Write-Step "Installing $DisplayName from $Source"

Stop-App
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null

# Copy the application, but never the build's own scratch output: a log from the
# build machine, and models that the app downloads on demand and that would turn a
# ~170MB install into a ~780MB one.
$skipDirs = @('models', 'audio')
Get-ChildItem -LiteralPath $Source -Force | ForEach-Object {
    if ($_.PSIsContainer) {
        if ($skipDirs -contains $_.Name) { return }
        Copy-Item -LiteralPath $_.FullName -Destination $InstallDir -Recurse -Force
        return
    }

    # Anything the user owns is kept as it is when upgrading.
    $dest = Join-Path $InstallDir $_.Name
    if (($UserData -contains $_.Name) -and (Test-Path -LiteralPath $dest)) { return }
    if ($_.Name -eq 'voice-dictation.log') { return }

    Copy-Item -LiteralPath $_.FullName -Destination $dest -Force
}

# Models live beside the exe and are large, so an upgrade links rather than recopies
# them when the source happens to have them already.
$srcModels = Join-Path $Source 'models'
$dstModels = Join-Path $InstallDir 'models'
if ((Test-Path -LiteralPath $srcModels) -and -not (Test-Path -LiteralPath $dstModels)) {
    Write-Step 'Copying speech models (this is the slow part)...'
    Copy-Item -LiteralPath $srcModels -Destination $InstallDir -Recurse -Force
}

$exe = Join-Path $InstallDir $ExeName
$version = (Get-Item $exe).VersionInfo.ProductVersion
if (-not $version) { $version = '1.0.0' }
$version = ($version -split '\+')[0]

if (-not $NoShortcut) {
    New-Shortcut -Path $Shortcut -Target $exe
    Write-Step "Added '$DisplayName' to the Start menu"
}
if ($Desktop) {
    New-Shortcut -Path $DesktopLnk -Target $exe
    Write-Step 'Added a Desktop shortcut'
}

if ($Startup) {
    New-ItemProperty -Path $RunKey -Name $AppName -Value "`"$exe`"" -PropertyType String -Force | Out-Null
    Write-Step 'Will start when you sign in'
}

# Add/Remove Programs. Per-user, so it needs no elevation and appears under
# "Apps & features" for this account only.
$size = [int]((Get-ChildItem -LiteralPath $InstallDir -Recurse -File -Force |
    Measure-Object -Property Length -Sum).Sum / 1KB)

New-Item -Path $UninstKey -Force | Out-Null
$props = @{
    DisplayName     = $DisplayName
    DisplayVersion  = $version
    Publisher       = $Publisher
    InstallLocation = $InstallDir
    DisplayIcon     = $exe
    EstimatedSize   = $size
    NoModify        = 1
    NoRepair        = 1
    UninstallString = "powershell -NoProfile -ExecutionPolicy Bypass -File `"$InstallDir\install.ps1`" -Uninstall"
}
foreach ($k in $props.Keys) {
    $type = if ($props[$k] -is [int]) { 'DWord' } else { 'String' }
    New-ItemProperty -Path $UninstKey -Name $k -Value $props[$k] -PropertyType $type -Force | Out-Null
}

# The uninstaller has to live with the app, not in the build folder.
Copy-Item -LiteralPath $MyInvocation.MyCommand.Path -Destination (Join-Path $InstallDir 'install.ps1') -Force

if (-not $Silent) {
    Write-Host ""
    Write-Host "$DisplayName $version installed." -ForegroundColor Green
    Write-Host "  Location:   $InstallDir"
    Write-Host "  Start menu: $DisplayName"
    Write-Host "  Uninstall:  Settings > Apps, or install.ps1 -Uninstall"
    Write-Host ""
    Write-Host "Press Win+\ to dictate." -ForegroundColor Cyan
}

Start-Process -FilePath $exe -WorkingDirectory $InstallDir
