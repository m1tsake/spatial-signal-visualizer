$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'The .NET Framework C# compiler was not found.'
}

$root = Split-Path -Parent $PSScriptRoot
$examples = Join-Path $root 'examples'
$singleExample = Get-Item -LiteralPath (Join-Path $examples 'dummy数据\12_1x1_0p5hz.txt')
$gridExample = Get-Item -LiteralPath (Join-Path $examples '多通道演示.txt')
$notice = Get-Item -LiteralPath (Join-Path $root '第三方色图许可.txt')
$icon = Join-Path $PSScriptRoot 'app.ico'
$sources = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | ForEach-Object FullName)

$destination = Join-Path $root 'dist'
New-Item -ItemType Directory -Path $destination -Force | Out-Null
$executable = Join-Path $destination '空间信号可视化.exe'
$compilerArgs = @(
    '/nologo'
    '/target:winexe'
    '/platform:anycpu'
    '/optimize+'
    '/unsafe+'
    '/codepage:65001'
    '/reference:System.Drawing.dll'
    '/reference:System.Windows.Forms.dll'
    '/reference:Accessibility.dll'
    "/out:$executable"
    "/win32icon:$icon"
    "/resource:$($singleExample.FullName),Example.CustomVoltage"
    "/resource:$($gridExample.FullName),Example.GridVoltage"
)
& $compiler @compilerArgs @sources
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE."
}
Copy-Item -LiteralPath $notice.FullName -Destination $destination
Get-Item -LiteralPath $executable
