# Builds SunshineBlackout.exe with the C# compiler that is already part of Windows. Nothing to install.
$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "The .NET Framework 4 compiler was not found at $csc" }

$out = Join-Path $PSScriptRoot 'SunshineBlackout.exe'
& $csc /nologo /target:winexe /platform:x64 "/out:$out" /r:System.Windows.Forms.dll /r:System.Drawing.dll (Join-Path $PSScriptRoot 'SunshineBlackout.cs')
if ($LASTEXITCODE -ne 0) { throw 'The build failed. If the tool is running, stop it first with: setup.ps1 -Remove' }
"Built $out"
