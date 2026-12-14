[CmdletBinding()]
param(
    [string]$Source,
    [string]$Sample,
    [ValidateRange(5, 10000)][int]$Frames = 80
)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
if (!$Source) { $Source = Join-Path $project 'src' }
if (!$Sample) { $Sample = Join-Path $project 'examples\dummy数据\25_64x64_60hz.txt' }
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
$runner = Join-Path $env:TEMP ('SpaceSignalBench-' + [guid]::NewGuid().ToString('N') + '.exe')
try {
    $sources = @(Get-ChildItem -LiteralPath $Source -Filter '*.cs' -File | ForEach-Object FullName)
    & $compiler /nologo /optimize+ /unsafe+ /codepage:65001 /target:exe /main:SpaceSignal.RenderBenchmark /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:Accessibility.dll "/out:$runner" @sources (Join-Path $PSScriptRoot 'RenderBenchmark.cs')
    if ($LASTEXITCODE -ne 0) { throw "Benchmark compilation failed ($LASTEXITCODE)." }
    & $runner (Resolve-Path -LiteralPath $Sample).Path $Frames
    if ($LASTEXITCODE -ne 0) { throw "Benchmark failed ($LASTEXITCODE)." }
}
finally {
    if (Test-Path -LiteralPath $runner) { Remove-Item -LiteralPath $runner }
}
