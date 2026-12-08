$ErrorActionPreference = "Continue"

$repoRoot    = "E:\NuRavenCorp\NuRavenCorpLLM"
$nuRavenRoot = "E:\NuRavenCorp"

# ── Helper ─────────────────────────────────────────────────────────────────────
function Start-DotNetServer {
    param([string]$Name, [string]$ProjectPath, [string]$Url)
    $port = ([uri]$Url).Port
    $listening = netstat -ano | Select-String ":$port\s+.*LISTENING"
    if ($listening) {
        Write-Host "✓ $Name already listening on $port — skipping" -ForegroundColor Green
        return
    }
    Write-Host "▶ Starting $Name on $Url ..." -ForegroundColor Cyan
    Start-Process powershell -ArgumentList "-NoProfile -ExecutionPolicy Bypass -Command `"cd '$ProjectPath'; dotnet run --urls '$Url' --no-launch-profile`"" -WindowStyle Minimized
}

function Start-DockerStack {
    param([string]$ComposeFile)
    if (-not (Test-Path $ComposeFile)) { Write-Warning "Compose file not found: $ComposeFile"; return }
    Write-Host "▶ Starting Docker stack: $ComposeFile" -ForegroundColor Cyan
    docker compose -f $ComposeFile up -d
}

function Ensure-ServiceAutomatic {
    param([string]$ServiceName)
    $svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if (-not $svc) { return }
    if ($svc.StartType -ne 'Automatic') {
        Set-Service -Name $ServiceName -StartupType Automatic
        Write-Host "✓ Set $ServiceName to Automatic startup" -ForegroundColor Green
    }
    if ($svc.Status -ne 'Running') {
        Start-Service -Name $ServiceName -ErrorAction SilentlyContinue
        Write-Host "▶ Started service: $ServiceName" -ForegroundColor Cyan
    } else {
        Write-Host "✓ Service $ServiceName already running" -ForegroundColor Green
    }
}

# ── 1. Docker stacks (crosssite + vllm) ───────────────────────────────────────
foreach ($compose in @("docker-compose.crosssite.yml", "docker-compose.vllm.yml")) {
    Start-DockerStack (Join-Path $repoRoot $compose)
}

# ── 2. WiseRavenShare full stack (Docker containers) ─────────────────────────
$wrsScript = "$nuRavenRoot\wiseravenshare\scripts\Start-WiseRavenShare-Api-Prod.ps1"
if (Test-Path $wrsScript) {
    Write-Host "▶ Starting WiseRavenShare stack via dedicated script..." -ForegroundColor Cyan
    & $wrsScript
} else {
    foreach ($name in @("wiseravenshare-api-prod", "wiseravenshare-mobile-web")) {
        $state = docker inspect --format '{{.State.Status}}' $name 2>&1
        if ($LASTEXITCODE -eq 0 -and $state -ne "running") {
            docker start $name
            Write-Host "▶ Started container: $name" -ForegroundColor Cyan
        }
    }
}

# ── 3. NuRavenCorpLLM .NET server (:5011) ────────────────────────────────────
Start-DotNetServer `
    -Name "NuRavenCorpLLM.Server" `
    -ProjectPath "$nuRavenRoot\NuRavenCorpLLM\nuravencorpllm.server" `
    -Url "http://localhost:5011"

# ── 4. WiseRavenShare .NET server (:5242) ─────────────────────────────────────
Start-DotNetServer `
    -Name "WiseRavenShare.Server" `
    -ProjectPath "$nuRavenRoot\wiseravenshare\wiseravenshare.Server" `
    -Url "http://localhost:5242"

# ── 5. VoterAlliance .NET server (:5056) ──────────────────────────────────────
Start-DotNetServer `
    -Name "VoterAlliance.Server" `
    -ProjectPath "$nuRavenRoot\Voter-Alliance\Voter-Alliance.Server" `
    -Url "http://localhost:5056"

# ── 6. WatuWeusiAlliance .NET server (:5116) ──────────────────────────────────
Start-DotNetServer `
    -Name "WatuWeusiAlliance.Server" `
    -ProjectPath "$nuRavenRoot\WatuWeusiAlliance\WatuWeusiAlliance.Server" `
    -Url "http://localhost:5116"

# ── 7. RavenMarket .NET server (:5133) ────────────────────────────────────────
Start-DotNetServer `
    -Name "RavenMarket.Server" `
    -ProjectPath "$nuRavenRoot\RavenMarket\RavenMarket.Server" `
    -Url "http://localhost:5133"

# ── 8. Python Matrix service (:8005) ──────────────────────────────────────────
$pythonPort8005 = netstat -ano | Select-String ":8005\s+.*LISTENING"
if (-not $pythonPort8005) {
    Write-Host "▶ Starting python-matrix on :8005 (WSL) ..." -ForegroundColor Cyan
    Start-Process powershell -ArgumentList @(
        "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
        "wsl -e bash -c 'cd /mnt/e/NuRavenCorp/wiseravenshare/wiseravenshare.Server/python-matrix && source .venv/bin/activate && uvicorn main:app --host 0.0.0.0 --port 8005'"
    ) -WindowStyle Minimized
} else {
    Write-Host "✓ python-matrix already on :8005" -ForegroundColor Green
}

# ── 9. Cloudflare Tunnels ──────────────────────────────────────────────────────
Ensure-ServiceAutomatic "Cloudflared agent"
Ensure-ServiceAutomatic "cloudflare tunnel (VoterAlliance)"

# ── 10. Health summary ────────────────────────────────────────────────────────
Write-Host ""
Write-Host "═══ NuRavenCorp Service Health ══════════════════════════════" -ForegroundColor Yellow
$checks = @(
    @{Name="NuRavenCorpLLM .NET (:5011)"; Url="http://localhost:5011/api/health"},
    @{Name="WiseRavenShare .NET (:5242) "; Url="http://localhost:5242/api/health"},
    @{Name="VoterAlliance .NET (:5056)  "; Url="http://localhost:5056/api/health"},
    @{Name="WatuWeusiAlliance   (:5116) "; Url="http://localhost:5116/api/health"},
    @{Name="RavenMarket         (:5133) "; Url="http://localhost:5133/api/health"},
    @{Name="Python Matrix       (:8005) "; Url="http://localhost:8005/health"},
    @{Name="LLM Docker          (:8103) "; Url="http://localhost:8103/v1/generate"}
)
foreach ($c in $checks) {
    try {
        $r = Invoke-WebRequest -Uri $c.Url -TimeoutSec 4 -UseBasicParsing -ErrorAction Stop
        Write-Host "  ✓ $($c.Name) : $($r.StatusCode)" -ForegroundColor Green
    } catch {
        $msg = $_.Exception.Message -split "`n" | Select-Object -First 1
        Write-Host "  ✗ $($c.Name) : $msg" -ForegroundColor Red
    }
}
Write-Host "════════════════════════════════════════════════════════════" -ForegroundColor Yellow

