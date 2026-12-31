param(
    [ValidateRange(1, 65535)]
    [int]$Port = 8080,
    [ValidateRange(1, 300)]
    [int]$TimeoutSeconds = 30
)

$ErrorActionPreference = 'Stop'

function Get-NInferProcesses {
    param([int]$Port)
    try {
        Get-CimInstance Win32_Process -Filter "Name = 'ninfer-serve.exe'" -ErrorAction Stop | Where-Object {
            if ($_.CommandLine -match '--port(?:=|\s+)"?(\d+)"?') {
                [int]$Matches[1] -eq $Port
            } else {
                # NInfer's default port when --port is omitted.
                $Port -eq 8080
            }
        }
    } catch {
        Write-Warning "Process lookup failed: $($_.Exception.Message)"
        return @()
    }
}

function Get-PortListeners {
    param([int]$Port)
    Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue
}

# 1. Stop matching NInfer servers.
foreach ($server in Get-NInferProcesses -Port $Port) {
    Write-Host "Stopping existing NInfer server PID $($server.ProcessId) on port $Port."
    try {
        Stop-Process -Id $server.ProcessId -Force -ErrorAction Stop
    } catch {
        Write-Warning "Stop-Process PID $($server.ProcessId) failed: $($_.Exception.Message)"
    }
}

# 2. Never kill strangers: if anything else still holds the port (e.g. Docker
#    port-forwards), refuse with a clear message instead of breaking it.
$holders = @()
foreach ($listener in Get-PortListeners -Port $Port) {
    $ownerId = $listener.OwningProcess
    if (-not $ownerId) { continue }
    try {
        $owner = Get-Process -Id $ownerId -ErrorAction Stop
        if ($owner.ProcessName -ne 'ninfer-serve') {
            $holders += "$($owner.ProcessName) (PID $ownerId)"
        }
    } catch {
        $holders += "PID $ownerId (lookup failed: $($_.Exception.Message))"
    }
}
if ($holders.Count -gt 0) {
    Write-Error "Port $Port is held by non-NInfer process: $($holders -join ', '). Not killing it; set NINFER_PORT to a free port."
    exit 1
}

# 3. Wait for the port to actually free (large-model CUDA teardown takes seconds).
$deadline = (Get-Date).AddSeconds($TimeoutSeconds)
do {
    Start-Sleep -Milliseconds 1000
    $remaining = @(Get-NInferProcesses -Port $Port)
    $listeners = @(Get-PortListeners -Port $Port)
} while ((($remaining.Count -gt 0) -or ($listeners.Count -gt 0)) -and ((Get-Date) -lt $deadline))

$remaining = @(Get-NInferProcesses -Port $Port)
$listeners = @(Get-PortListeners -Port $Port)
if (($remaining.Count -gt 0) -or ($listeners.Count -gt 0)) {
    Write-Error "NInfer server on port $Port is still running."
    exit 1
}

Write-Host "Port $Port is free."
exit 0
