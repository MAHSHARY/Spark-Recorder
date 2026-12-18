param(
    [string]$Configuration = "Release",
    [string]$Version = "1.5.1",
    [switch]$IncludeFfmpeg = $true
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$appProj = Join-Path $repoRoot "src\SparkRecorder.App\SparkRecorder.App.csproj"
$iconPath = Join-Path $repoRoot "src\SparkRecorder.App\Assets\SparkRecorder.ico"
$wxsPath = Join-Path $PSScriptRoot "SparkRecorder.wxs"
$distRoot = Join-Path $repoRoot "dist"
$stageDir = Join-Path $distRoot "msi_stage"
$msiPath = Join-Path $distRoot "SparkRecorder-$Version-x64.msi"

$wixCmd = Get-Command wix -ErrorAction SilentlyContinue
if (-not $wixCmd) {
    $env:PATH = "$env:USERPROFILE\.dotnet\tools;$env:PATH"
    $wixCmd = Get-Command wix -ErrorAction SilentlyContinue
}
if (-not $wixCmd) {
    throw "WiX CLI (wix) not found. Install via: dotnet tool install --global wix"
}

Write-Host "=== Publishing Spark Recorder v$Version for MSI ($Configuration, win-x64) ===" -ForegroundColor Cyan
if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
if (Test-Path $msiPath) { Remove-Item $msiPath -Force }
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

dotnet publish $appProj `
    -c $Configuration `
    -r win-x64 `
    -p:Platform=x64 `
    --self-contained true `
    -p:WindowsPackageType=None `
    -p:WindowsAppSDKSelfContained=true `
    -o $stageDir

if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# Remove PDBs from installer payload
Get-ChildItem $stageDir -Filter "*.pdb" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

# Bundle FFmpeg into MSI payload
if ($IncludeFfmpeg) {
    $ffmpegExe = (Get-Command ffmpeg.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source)
    if (-not $ffmpegExe) {
        $wingetPkgs = Join-Path $env:LOCALAPPDATA "Microsoft\WinGet\Packages"
        if (Test-Path $wingetPkgs) {
            $ffmpegExe = Get-ChildItem $wingetPkgs -Recurse -Filter "ffmpeg.exe" -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
        }
    }
    if ($ffmpegExe -and (Test-Path $ffmpegExe)) {
        $ffDir = Join-Path $stageDir "ffmpeg"
        New-Item -ItemType Directory -Force -Path $ffDir | Out-Null
        Copy-Item $ffmpegExe (Join-Path $ffDir "ffmpeg.exe") -Force
        $ffprobeExe = Join-Path (Split-Path -Parent $ffmpegExe) "ffprobe.exe"
        if (Test-Path $ffprobeExe) { Copy-Item $ffprobeExe (Join-Path $ffDir "ffprobe.exe") -Force }
        Write-Host "Bundled FFmpeg into MSI payload from $ffmpegExe" -ForegroundColor Green
    }
}

Write-Host "=== Building Windows MSI Installer (WiX v5) ===" -ForegroundColor Cyan
& $wixCmd.Source build $wxsPath `
    -arch x64 `
    -d "ProductVersion=$Version" `
    -d "PublishDir=$stageDir" `
    -d "IconPath=$iconPath" `
    -o $msiPath

if ($LASTEXITCODE -ne 0) { throw "WiX MSI build failed with exit code $LASTEXITCODE" }

# Clean up staging directory after MSI is built
Remove-Item $stageDir -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "Windows MSI Installer built successfully:" -ForegroundColor Green
Write-Host "  MSI: $msiPath"
