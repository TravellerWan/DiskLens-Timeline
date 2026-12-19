param([switch]$Stage)
$ErrorActionPreference = 'Stop'
$oldTemp, $oldTmp = $env:TEMP, $env:TMP
Push-Location -LiteralPath $PSScriptRoot
try {
    $env:TEMP = $env:TMP = (New-Item -ItemType Directory -Path .\build -Force).FullName
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $compiler /nologo /target:winexe /platform:x64 /optimize+ /utf8output /codepage:65001 /win32manifest:app.manifest /out:build\DiskLens.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.Management.dll /r:System.Xml.dll storage.cs dashboard.cs analytics.cs report_view.cs system_trace.cs system_view.cs overview.cs cleanup.cs cleanup_view.cs
    if ($LASTEXITCODE) { throw '编译失败' }
    if (-not $Stage) { Copy-Item -LiteralPath build\DiskLens.exe -Destination .\DiskLens.exe -Force }
} finally {
    $env:TEMP, $env:TMP = $oldTemp, $oldTmp
    Pop-Location
}
