<#
.SYNOPSIS
  Runs the Hide and Seek server locally and shares it through a Cloudflare quick tunnel, for testing with friends.
.DESCRIPTION
  Starts the server (Development profile: simulated players allowed) on http://localhost:5080 unless one is
  already running, then opens a quick tunnel and prints the https://….trycloudflare.com address to give testers.
  No Cloudflare account is needed. The address changes every time; Ctrl+C stops the tunnel (and the server if
  this script started it). Not for public use: quick tunnels have no uptime guarantee.
.EXAMPLE
  tools/Start-TestTunnel.ps1
#>
param([int] $Port = 5080)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

$cloudflared = (Get-Command cloudflared -ErrorAction SilentlyContinue).Source
if (-not $cloudflared) {
    $cloudflared = @("${env:ProgramFiles(x86)}\cloudflared\cloudflared.exe", "$env:ProgramFiles\cloudflared\cloudflared.exe") |
        Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $cloudflared) { throw "cloudflared not found. Install it with: winget install --id Cloudflare.cloudflared -e" }

function Test-Server {
    try { (Invoke-RestMethod "http://localhost:$Port/health" -TimeoutSec 2).status -eq 'ok' } catch { $false }
}

$server = $null
if (Test-Server) {
    Write-Host "Using the server already running on port $Port."
} else {
    Write-Host "Starting the server on port $Port..."
    $server = Start-Process dotnet -PassThru -WindowStyle Minimized -ArgumentList @(
        'run', '--project', "`"$root\src\HideAndSeek.Server`"", '--launch-profile', 'Development', '--urls', "http://localhost:$Port")
    $deadline = (Get-Date).AddSeconds(90)
    while (-not (Test-Server)) {
        if ($server.HasExited -or (Get-Date) -gt $deadline) { throw "The server did not start." }
        Start-Sleep -Seconds 1
    }
}

$log = Join-Path $env:TEMP "hideandseek-tunnel.log"
Remove-Item $log -ErrorAction SilentlyContinue
$tunnel = Start-Process $cloudflared -PassThru -NoNewWindow -RedirectStandardError $log -ArgumentList @(
    'tunnel', '--no-autoupdate', '--url', "http://localhost:$Port")
try {
    $url = $null
    $deadline = (Get-Date).AddSeconds(60)
    while (-not $url) {
        if ($tunnel.HasExited -or (Get-Date) -gt $deadline) { throw "The tunnel did not start. See $log" }
        Start-Sleep -Seconds 1
        $url = Select-String -Path $log -Pattern 'https://[a-z0-9-]+\.trycloudflare\.com' -ErrorAction SilentlyContinue |
            Select-Object -First 1 | ForEach-Object { $_.Matches[0].Value }
    }
    Write-Host ""
    Write-Host "Server address for testers:  $url" -ForegroundColor Green
    Write-Host "(Plugin: Settings -> Server. Health check: $url/health)"
    Write-Host "Press Ctrl+C to stop."
    $tunnel.WaitForExit()
} finally {
    if (-not $tunnel.HasExited) { $tunnel.Kill() }
    if ($server -and -not $server.HasExited) { Stop-Process -Id $server.Id -Force; Get-Process HideAndSeek.Server -ErrorAction SilentlyContinue | Stop-Process -Force }
}
