# PowerShell script to stop all MCP servers launched via run-all-mcp-servers.ps1

param(
    [string]$PidDirectory
)

Write-Host "Stopping MCP servers..." -ForegroundColor Cyan

# Determine script directory
$scriptDir = $PSScriptRoot
if (-not $scriptDir) {
    $scriptDir = Split-Path -Parent -Path $MyInvocation.MyCommand.Definition
}
if (-not $scriptDir) {
    $scriptDir = $PWD.Path
}

if (-not $PidDirectory) {
    $PidDirectory = Join-Path $scriptDir 'tmp/pids'
}

if (-not (Test-Path $PidDirectory)) {
    Write-Host "PID directory not found: $PidDirectory" -ForegroundColor Yellow
    return
}

$pidFiles = Get-ChildItem -Path $PidDirectory -Filter '*.pid' -ErrorAction SilentlyContinue
if (-not $pidFiles) {
    Write-Host "No PID files found." -ForegroundColor Yellow
    return
}

foreach ($file in $pidFiles) {
    try {
        $serverPid = Get-Content -Path $file.FullName | Select-Object -First 1
        if ($serverPid) {
            $process = Get-Process -Id $serverPid -ErrorAction SilentlyContinue
            if ($process) {
                Write-Host "Stopping $($file.BaseName) (PID: $serverPid)..." -ForegroundColor Yellow
                Stop-Process -Id $serverPid -ErrorAction SilentlyContinue
                if (Get-Process -Id $serverPid -ErrorAction SilentlyContinue) {
                    Start-Sleep -Seconds 3
                    if (Get-Process -Id $serverPid -ErrorAction SilentlyContinue) {
                        Write-Host "Forcing termination of PID $serverPid" -ForegroundColor Red
                        Stop-Process -Id $serverPid -Force -ErrorAction SilentlyContinue
                    }
                }
                Write-Host "Stopped $($file.BaseName)" -ForegroundColor Green
            } else {
                Write-Host "Process with PID $serverPid not running" -ForegroundColor Yellow
            }
        }
    } catch {
        Write-Warning "Failed to stop process in $($file.Name): $_"
    } finally {
        Remove-Item $file.FullName -ErrorAction SilentlyContinue
    }
}

Write-Host "All servers stopped." -ForegroundColor Cyan

