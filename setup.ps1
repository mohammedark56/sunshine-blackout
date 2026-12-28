# Starts SunshineBlackout now and at every Windows sign-in (current user only, no admin needed).
# setup.ps1 -Remove  stops it and takes it out of startup.
param([switch]$Remove)

$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'SunshineBlackout.exe'
$shortcut = Join-Path $PSScriptRoot 'shortcut.txt'
$link = Join-Path ([Environment]::GetFolderPath('Startup')) 'SunshineBlackout.lnk'

if (-not $Remove) {
    if (-not (Test-Path $exe)) { & (Join-Path $PSScriptRoot 'build.ps1') }
    if (-not (Test-Path $shortcut)) {
        'Press the shortcut you want to use in the window that opened.'
        Start-Process $exe -ArgumentList '--set-shortcut' -Wait
    }
}

Get-Process SunshineBlackout -ErrorAction SilentlyContinue | Stop-Process -Force -Confirm:$false
# If it was stopped while the monitors were off, switch them back on
if (Test-Path (Join-Path $PSScriptRoot 'monitors-off.flag')) { Start-Process $exe -ArgumentList '--wake' -Wait }

if ($Remove) {
    if (Test-Path $link) { Remove-Item $link -Confirm:$false }
    'Removed. Screens will stay on while someone is connected.'
    return
}

$s = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
$s.TargetPath = $exe
$s.WorkingDirectory = $PSScriptRoot
$s.Description = 'Black PC screens while connected with Moonlight or Chrome Remote Desktop'
$s.Save()

Start-Process explorer.exe -ArgumentList "`"$link`""   # start it the same way Windows will
Start-Sleep -Seconds 4
"Starts at sign-in: $(Test-Path $link)"
"Running: $([bool](Get-Process SunshineBlackout -ErrorAction SilentlyContinue))"
if (Test-Path $shortcut) { 'Shortcut: saved. To change it, run: .\SunshineBlackout.exe --set-shortcut' }
else { 'Shortcut: none chosen. To choose one, run: .\SunshineBlackout.exe --set-shortcut' }
