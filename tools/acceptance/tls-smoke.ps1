# H3 acceptance checks (2026-12-13). Run from the repository root against a running stack.
#
#   powershell -NoProfile -File tools/acceptance/tls-smoke.ps1 `
#       -BaseUrl https://entask.example.com -AdminPassword '...'
#
# Internal-CA mode:
#
#   powershell -NoProfile -File tools/acceptance/tls-smoke.ps1 `
#       -BaseUrl https://192.168.1.10 -AdminPassword '...' `
#       -ComposeOverride docker-compose.tls-internal.yml -Insecure
#
# Checks:
#   A. The app port is loopback-only: compose config says 127.0.0.1, the loopback address
#      accepts the port, and the machine's LAN address refuses it.
#   B. A forged X-Forwarded-For does not reach the application: log in through the edge with
#      `X-Forwarded-For: 203.0.113.7`, then read the newest RefreshTokens.CreatedByIp from the
#      database. It must be the real peer address, not the forged value.
#
# Exit code 0 = both checks passed; 1 = a check failed (the failing check is named).
# ASCII-only on purpose: this file may be read by Windows PowerShell under a non-UTF-8 code page.

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$BaseUrl,
    # Optional: when omitted, ADMIN_PASSWORD is read from ./.env (the compose file's env file).
    [string]$AdminPassword,
    [string]$AdminUsername = 'admin',
    [string]$ComposeBase = 'docker-compose.yml',
    [string]$ComposeOverride = 'docker-compose.tls.yml',
    [string]$DbService = 'db',
    [string]$DbName = 'entask',
    [string]$DbUser = 'entask',
    [switch]$Insecure
)

$ErrorActionPreference = 'Stop'
$composeArgs = @('-f', $ComposeBase, '-f', $ComposeOverride)
$failed = New-Object System.Collections.Generic.List[string]

function Fail([string]$message) {
    Write-Host "FAIL: $message"
    $script:failed.Add($message)
}

function Pass([string]$message) {
    Write-Host "PASS: $message"
}

function Test-TcpPort([string]$targetHost, [int]$port, [int]$timeoutMs = 1500) {
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $task = $client.ConnectAsync($targetHost, $port)
        if (-not $task.Wait($timeoutMs)) { return $false }
        return $client.Connected
    } catch {
        return $false
    } finally {
        $client.Close()
    }
}

# ADMIN_PASSWORD may be omitted: read it from ./.env (the compose file's env file).
if ([string]::IsNullOrWhiteSpace($AdminPassword)) {
    $envFile = Join-Path (Get-Location) '.env'
    if (Test-Path -LiteralPath $envFile) {
        # Select-String detects the file's BOM; Get-Content without -Encoding reads the ANSI
        # code page and misses a UTF-16 .env (PowerShell 5.1's Out-File default).
        $line = (Select-String -Path $envFile -Pattern '^ADMIN_PASSWORD=' |
            Select-Object -First 1).Line
        if ($line) {
            $AdminPassword = $line.Substring('ADMIN_PASSWORD='.Length).Trim()
            $AdminPassword = $AdminPassword.Trim([char]39, [char]34)
        }
    }
}
if ([string]::IsNullOrWhiteSpace($AdminPassword)) {
    Fail 'no admin password: pass -AdminPassword or set ADMIN_PASSWORD in .env'
    Write-Host 'RESULT: FAIL'
    exit 1
}

# --- Check A: the app port is loopback-only ---------------------------------------------------

$configJson = & docker compose @composeArgs config --format json
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace(($configJson | Out-String))) {
    Fail 'docker compose config failed'
    Write-Host 'RESULT: FAIL'
    exit 1
}
$config = ($configJson | Out-String) | ConvertFrom-Json
$appPorts = @($config.services.app.ports)
if ($appPorts.Count -eq 0) {
    Fail 'compose config publishes no app port'
    $publishedPort = 8080
} else {
    $badBindings = @($appPorts | Where-Object { $_.host_ip -ne '127.0.0.1' })
    if ($badBindings.Count -gt 0) {
        $rendered = ($badBindings | ForEach-Object { "$($_.host_ip):$($_.published)" }) -join ', '
        Fail "app port is not loopback-only: $rendered"
    } else {
        Pass 'compose config publishes the app port on 127.0.0.1 only'
    }
    $publishedPort = 8080
    if ($appPorts[0].published) { $publishedPort = [int]$appPorts[0].published }
}

if (Test-TcpPort '127.0.0.1' $publishedPort) {
    Pass "127.0.0.1:$publishedPort accepts connections"
} else {
    Fail "127.0.0.1:$publishedPort refused the connection (is the stack up?)"
}

$lanAddress = (Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
    Where-Object { $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*' } |
    Select-Object -First 1).IPAddress
if ($lanAddress) {
    if (Test-TcpPort $lanAddress $publishedPort 1000) {
        Fail "${lanAddress}:$publishedPort accepts LAN connections; the app port must be loopback-only"
    } else {
        Pass "${lanAddress}:$publishedPort refuses LAN connections"
    }
} else {
    Write-Host 'SKIP: no non-loopback IPv4 address found for the LAN check'
}

# --- Check B: a forged X-Forwarded-For does not reach the app ---------------------------------

$loginUri = ($BaseUrl.TrimEnd('/')) + '/api/auth/login'
$body = @{ Username = $AdminUsername; Password = $AdminPassword } | ConvertTo-Json -Compress
$bodyFile = [System.IO.Path]::GetTempFileName()
$responseFile = [System.IO.Path]::GetTempFileName()
try {
    [System.IO.File]::WriteAllText($bodyFile, $body, (New-Object System.Text.UTF8Encoding($false)))
    $curlArgs = @(
        '-s', '-o', $responseFile, '-w', '%{http_code}',
        '-H', 'Content-Type: application/json',
        '-H', 'X-Forwarded-For: 203.0.113.7',
        '--data-binary', "@$bodyFile"
    )
    if ($Insecure) { $curlArgs = @('-k') + $curlArgs }
    $status = (& curl.exe @curlArgs $loginUri) | Out-String
    $status = $status.Trim()
    if ($status -ne '200') {
        $detail = ''
        if (Test-Path -LiteralPath $responseFile) { $detail = (Get-Content -LiteralPath $responseFile -Raw) }
        Fail "login through the edge returned HTTP $status; body: $detail"
    } else {
        $sql = 'SELECT "CreatedByIp" FROM "RefreshTokens" ORDER BY "CreatedAt" DESC LIMIT 1;'
        # Feed the SQL on stdin: PowerShell 5.1 drops embedded double quotes when passing a
        # native command argument, which turns "RefreshTokens" into an unquoted (lowercase) name.
        $recordedIp = (($sql | & docker compose @composeArgs exec -T $DbService psql -U $DbUser -d $DbName -tA) | Out-String).Trim()
        if ($recordedIp -eq '203.0.113.7') {
            Fail "forged X-Forwarded-For reached the app: RefreshTokens.CreatedByIp = $recordedIp"
        } elseif ([string]::IsNullOrWhiteSpace($recordedIp)) {
            Fail 'could not read RefreshTokens.CreatedByIp (empty result)'
        } else {
            Pass "forged X-Forwarded-For was overwritten; newest refresh token recorded peer $recordedIp"
        }
    }
} finally {
    Remove-Item -LiteralPath $bodyFile, $responseFile -ErrorAction SilentlyContinue
}

if ($failed.Count -gt 0) {
    Write-Host "RESULT: FAIL ($($failed.Count) check(s))"
    exit 1
}
Write-Host 'RESULT: PASS'
