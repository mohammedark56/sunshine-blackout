# Starts Remote Blackout now and at every Windows sign-in (current user only, no admin needed).
# setup.ps1 -Remove  stops it and takes it out of startup and the Start menu.
param([switch]$Remove)

$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'RemoteBlackout.exe'
$settings = Join-Path $PSScriptRoot 'settings.txt'
$startup = Join-Path ([Environment]::GetFolderPath('Startup')) 'Remote Blackout.lnk'
$menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Remote Blackout settings.lnk'

if (-not $Remove) {
    if (-not (Test-Path $exe)) { & (Join-Path $PSScriptRoot 'build.ps1') }
    if (-not (Test-Path $settings)) {
        'Choose your apps and press your own shortcut in the window that opened, then click Save.'
        Start-Process $exe -ArgumentList '--settings' -Wait
    }
}

Get-Process RemoteBlackout -ErrorAction SilentlyContinue | Stop-Process -Force -Confirm:$false
# If it was stopped while the monitors were off, switch them back on
if (Test-Path (Join-Path $PSScriptRoot 'monitors-off.flag')) { Start-Process $exe -ArgumentList '--wake' -Wait }

if ($Remove) {
    foreach ($link in $startup, $menu) { if (Test-Path $link) { Remove-Item $link -Confirm:$false } }
    'Removed. The screens will stay on while someone is connected.'
    return
}

$shell = New-Object -ComObject WScript.Shell
foreach ($link in $startup, $menu) {
    $s = $shell.CreateShortcut($link)
    $s.TargetPath = $exe
    $s.WorkingDirectory = $PSScriptRoot
    if ($link -eq $menu) { $s.Arguments = '--settings' }
    $s.Description = 'Turns this PC''s screens black while you are connected from somewhere else'
    $s.Save()
}

Start-Process explorer.exe -ArgumentList "`"$startup`""   # start it the same way Windows will
Start-Sleep -Seconds 4
"Starts at sign-in: $(Test-Path $startup)"
"Running: $([bool](Get-Process RemoteBlackout -ErrorAction SilentlyContinue))"
'To change your choices, open "Remote Blackout settings" from the Start menu.'
