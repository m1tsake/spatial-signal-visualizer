[CmdletBinding()]
param(
    [string]$Executable
)

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
if (!$Executable) {
    $Executable = Join-Path $project 'dist\空间信号可视化.exe'
}
$Executable = (Resolve-Path -LiteralPath $Executable).Path
$sample = Join-Path $project 'examples\dummy数据\23_48x48_30hz.txt'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}

# Run on an unobstructed interactive Windows desktop. The test samples the displayed window.
$scratch = Join-Path $PSScriptRoot ('.repaint-' + [guid]::NewGuid().ToString('N'))
$testDirectory = New-Item -ItemType Directory -Path $scratch
try {
    $app = Join-Path $testDirectory.FullName 'SpaceSignal.exe'
    $runner = Join-Path $testDirectory.FullName 'ReplayPaintTest.exe'
    Copy-Item -LiteralPath $Executable -Destination $app
    & $compiler /nologo /unsafe+ /codepage:65001 /target:exe /reference:System.Drawing.dll /reference:System.Windows.Forms.dll "/out:$runner" (Join-Path $PSScriptRoot 'ReplayPaintTest.cs')
    if ($LASTEXITCODE -ne 0) { throw "Test compilation failed with exit code $LASTEXITCODE." }

    foreach ($gpu in 0, 1) {
        @('[visualization]', 'refresh-limit=240', 'smooth-playback=1', "gpu-enabled=$gpu") |
            Set-Content -LiteralPath (Join-Path $testDirectory.FullName 'visualize-settings.ini') -Encoding ascii
        @('style=Mountain', 'loop=True', 'top-bar-collapsed=False', 'bottom-bar-collapsed=False') |
            Set-Content -LiteralPath (Join-Path $testDirectory.FullName 'visualize-view.ini') -Encoding ascii
        & $runner $app $sample $gpu
        if ($LASTEXITCODE -ne 0) { throw "Repaint regression test failed with GPU setting $gpu." }
    }
}
finally {
    $resolved = Get-Item -LiteralPath $scratch -ErrorAction SilentlyContinue
    if ($resolved -and $resolved.FullName -eq $testDirectory.FullName -and
        !($resolved.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $resolved.FullName -Recurse -Force
    }
}
