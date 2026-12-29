# Compile the widget plus the screenshot harness and capture every UI surface.
param([string]$Out = (Join-Path $env:TEMP 'dsh-float-ui'))
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$exe = Join-Path $Out 'ui-shots.exe'
& $csc /nologo /target:winexe "/out:$exe" /main:DshFloatWidgetShots.Shots /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Net.Http.dll (Join-Path $root 'src\DshFloatWidget.cs') (Join-Path $PSScriptRoot 'ui-shots.cs')
if ($LASTEXITCODE -ne 0) { throw "csc failed: $LASTEXITCODE" }
$p = Start-Process $exe -ArgumentList "`"$Out`"" -PassThru
if (-not $p.WaitForExit(60000)) { $p.Kill(); throw 'harness timeout' }
Get-ChildItem $Out -Filter *.png | ForEach-Object Name
