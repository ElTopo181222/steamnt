# Compila y ejecuta las pruebas en una carpeta temporal. No toca Steam ni tus datos.
# Uso: .\test.ps1 [texto para filtrar]
param([string]$Filter = '')
$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$out = Join-Path ([IO.Path]::GetTempPath()) ("steamnt-tests-bin-" + $PID)
New-Item -ItemType Directory -Force $out | Out-Null
try {
    $sources = Get-ChildItem (Join-Path $PSScriptRoot 'src'), (Join-Path $PSScriptRoot 'tests') -Recurse -Filter *.cs | ForEach-Object { $_.FullName }
    & $csc /nologo /target:exe /main:Steamnt.Tests.Runner /codepage:65001 /out:"$out\tests.exe" `
        /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
        /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:Microsoft.VisualBasic.dll `
        $sources
    if ($LASTEXITCODE -ne 0) { throw "Error de compilación ($LASTEXITCODE)" }
    if ($Filter) { & "$out\tests.exe" $Filter } else { & "$out\tests.exe" }
    $code = $LASTEXITCODE
}
finally { Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue }
exit $code