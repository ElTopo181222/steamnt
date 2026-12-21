# Compila steamn't con el compilador de .NET Framework 4.8 incluido en Windows (sin SDK).
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "No se encuentra csc.exe en $csc" }

$out = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $out | Out-Null
$sources = Get-ChildItem (Join-Path $root 'src') -Recurse -Filter *.cs | ForEach-Object { $_.FullName }

& $csc /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 `
    /out:"$out\steamnt.exe" /win32icon:"$root\assets\steamnt.ico" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:Microsoft.VisualBasic.dll `
    $sources
if ($LASTEXITCODE -ne 0) { throw "Error de compilación ($LASTEXITCODE)" }
Write-Host "OK -> $out\steamnt.exe"
