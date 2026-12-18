param(
    [string]$Configuration = "Release",
    [string]$Version = "1.5.0",
    [switch]$IncludeFfmpeg = $true
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$appProj = Join-Path $repoRoot "src\SparkRecorder.App\SparkRecorder.App.csproj"
$distRoot = Join-Path $repoRoot "dist"
$portableDir = Join-Path $distRoot "SparkRecorder-Portable-win-x64"
$zipPath = Join-Path $distRoot "SparkRecorder-$Version-Portable-win-x64.zip"

Write-Host "=== Publishing Spark Recorder v$Version Portable (win-x64, $Configuration) ===" -ForegroundColor Cyan

Get-Process -Name "SparkRecorder" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300
if (Test-Path $portableDir) { Remove-Item $portableDir -Recurse -Force }
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
New-Item -ItemType Directory -Force -Path $portableDir | Out-Null

dotnet publish $appProj `
    -c $Configuration `
    -r win-x64 `
    -p:Platform=x64 `
    --self-contained true `
    -p:WindowsPackageType=None `
    -p:WindowsAppSDKSelfContained=true `
    -o $portableDir

if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# Create portable.marker so settings & SQLite database stay inside ./Data/
Set-Content -Path (Join-Path $portableDir "portable.marker") -Value "Spark Recorder Portable Mode v$Version"

# Bundle ffmpeg.exe & ffprobe.exe into ./ffmpeg/ for zero-dependency portability
if ($IncludeFfmpeg) {
    $ffmpegExe = (Get-Command ffmpeg.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source)
    if (-not $ffmpegExe) {
        $wingetPkgs = Join-Path $env:LOCALAPPDATA "Microsoft\WinGet\Packages"
        if (Test-Path $wingetPkgs) {
            $ffmpegExe = Get-ChildItem $wingetPkgs -Recurse -Filter "ffmpeg.exe" -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
        }
    }
    if ($ffmpegExe -and (Test-Path $ffmpegExe)) {
        $ffDir = Join-Path $portableDir "ffmpeg"
        New-Item -ItemType Directory -Force -Path $ffDir | Out-Null
        Copy-Item $ffmpegExe (Join-Path $ffDir "ffmpeg.exe") -Force
        $ffprobeExe = Join-Path (Split-Path -Parent $ffmpegExe) "ffprobe.exe"
        if (Test-Path $ffprobeExe) {
            Copy-Item $ffprobeExe (Join-Path $ffDir "ffprobe.exe") -Force
        }
        Write-Host "Bundled FFmpeg from $ffmpegExe" -ForegroundColor Green
    } else {
        Write-Warning "ffmpeg.exe not found locally; portable build will look for FFmpeg on system PATH."
    }
}

Compress-Archive -Path "$portableDir\*" -DestinationPath $zipPath -CompressionLevel Optimal
Write-Host "Portable build ready:" -ForegroundColor Green
Write-Host "  Folder: $portableDir"
Write-Host "  ZIP:    $zipPath"
