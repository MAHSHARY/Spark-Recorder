param(
    [switch]$RemoveUserData = $false
)

$ErrorActionPreference = "Stop"
Write-Host "=== Uninstalling Spark Recorder ===" -ForegroundColor Cyan

# 1. Uninstall MSI package if installed
$uninstallRoots = @(
    "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*",
    "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*"
)
foreach ($root in $uninstallRoots) {
    $entries = Get-ItemProperty $root -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -eq "Spark Recorder" }
    foreach ($entry in $entries) {
        if ($entry.PSChildName -match "^\{[0-9A-Fa-f-]+\}$") {
            Write-Host "Uninstalling MSI product $($entry.PSChildName)..."
            Start-Process "msiexec.exe" -ArgumentList "/x $($entry.PSChildName) /qn" -Wait
        }
    }
}

# 2. Remove Windows Startup registry entry if present
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
if (Test-Path $runKey) {
    Remove-ItemProperty -Path $runKey -Name "SparkRecorder" -ErrorAction SilentlyContinue
}

# 3. Optionally clean local settings/database/logs
if ($RemoveUserData) {
    $dataDir = Join-Path $env:LOCALAPPDATA "SparkRecorder"
    if (Test-Path $dataDir) {
        Remove-Item $dataDir -Recurse -Force
        Write-Host "Removed user data directory: $dataDir"
    }
}

Write-Host "Spark Recorder has been cleanly uninstalled." -ForegroundColor Green
