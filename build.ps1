$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$refDir = "C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8.1"
$lsDir = Join-Path $root "tools\LiveSplit"
$outDir = Join-Path $root "bin\Release"
$outDll = Join-Path $outDir "LiveSplit.AverageResetChance.dll"

if (-not (Test-Path $csc)) {
    throw "csc.exe not found at $csc"
}
if (-not (Test-Path (Join-Path $lsDir "LiveSplit.Core.dll"))) {
    throw "LiveSplit.Core.dll not found in $lsDir"
}

New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$sources = @(
    "src\AssemblyInfo.cs",
    "src\ResetChanceCalculator.cs",
    "src\AverageResetChanceSettings.cs",
    "src\AverageDisplayAugmenter.cs",
    "src\AugmentingComponentProxy.cs",
    "src\AverageResetChanceComponent.cs",
    "src\AverageResetChanceFactory.cs"
) | ForEach-Object { Join-Path $root $_ }

$args = @(
    "/nologo",
    "/target:library",
    "/platform:anycpu",
    "/optimize+",
    "/warn:4",
    "/noconfig",
    "/nostdlib+",
    "/out:$outDll",
    "/r:$refDir\mscorlib.dll",
    "/r:$refDir\System.dll",
    "/r:$refDir\System.Core.dll",
    "/r:$refDir\System.Drawing.dll",
    "/r:$refDir\System.Windows.Forms.dll",
    "/r:$refDir\System.Xml.dll",
    "/r:$lsDir\LiveSplit.Core.dll",
    "/r:$lsDir\UpdateManager.dll"
) + $sources

Write-Host "Building $outDll ..."
& $csc @args
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

$info = Get-Item $outDll
Write-Host "Build succeeded: $($info.FullName) ($($info.Length) bytes)"
