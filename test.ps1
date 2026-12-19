$ErrorActionPreference = 'Stop'
$oldTemp, $oldTmp = $env:TEMP, $env:TMP
Push-Location -LiteralPath $PSScriptRoot
try {
    $env:TEMP = $env:TMP = (New-Item -ItemType Directory -Path .\build -Force).FullName
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $compiler /nologo /platform:x64 /optimize+ /utf8output /codepage:65001 /out:build\checks.exe /r:System.IO.Compression.dll /r:System.Management.dll /r:System.Xml.dll storage.cs analytics.cs system_trace.cs cleanup.cs checks.cs
    if ($LASTEXITCODE) { throw '测试编译失败' }
    & .\build\checks.exe
    if ($LASTEXITCODE) { throw '测试失败' }
} finally {
    $env:TEMP, $env:TMP = $oldTemp, $oldTmp
    Pop-Location
}
