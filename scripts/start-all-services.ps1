#Requires -Version 5.1
# =============================================================================
# NuRavenCorp - Full Service Startup Script
# Usage:
#   .\start-all-services.ps1                    (start everything)
#   .\start-all-services.ps1 -Stage databases   (one stage only)
#   .\start-all-services.ps1 -DryRun            (preview without starting)
# =============================================================================
param(
    [ValidateSet("all","databases","inference","apis","frontends","agents","tunnels")]
    [string]$Stage = "all",
    [switch]$DryRun
)

$ErrorActionPreference = "Continue"

function Write-Header([string]$text) {
    Write-Host ""
    Write-Host "=== $text ===" -ForegroundColor Cyan
}

function Start-Container([string[]]$names) {
    foreach ($name in $names) {
        $state = docker inspect $name --format "{{.State.Status}}" 2>$null
        if ($state -eq "running") {
            Write-Host "  [OK] $name  (already running)" -ForegroundColor DarkGray
            continue
        }
        if ($DryRun) {
            Write-Host "  [DRY] docker start $name" -ForegroundColor Yellow
            continue
        }
        $result = docker start $name 2>&1
        if ($LASTEXITCODE -eq 0) {
            Write-Host "  [START] $name" -ForegroundColor Green
        } else {
            Write-Host "  [FAIL]  $name -- $result" -ForegroundColor Red
        }
    }
}

function Probe-Http([string]$url, [string]$label) {
    if ($DryRun) { return }
    try {
        $code = & curl.exe -sS -o NUL -w "%{http_code}" --max-time 5 $url 2>$null
        $ok = $code -match "^[23]"
        $color = if ($ok) { "Green" } else { "Yellow" }
        $icon  = if ($ok) { "[OK]" } else { "[??]" }
        Write-Host "    $icon $label  -->  $code  ($url)" -ForegroundColor $color
    } catch {
        Write-Host "    [ERR] $label  -->  unreachable" -ForegroundColor Red
    }
}

# --- STAGE 1: DATABASES ---
function Start-Databases {
    Write-Header "STAGE 1 - DATABASES"
    Start-Container @(
        "nuravencorpllm-postgres-1",        # NuRaven main DB          :5435
        "nuravencorpllm-redis-1",           # NuRaven cache            :6381
        "voter-alliance-postgres-1",        # VoterAlliance DB         :15480
        "wiserraven-postgres-prod",         # WiseRavenStream DB       :5432
        "neurocentricaiserver-postgres-1",  # NeuroCentricAI API DB    :5433
        "neurocentricai-postgres"           # NeuroCentricAI pipeline  :15433
    )
    Start-Sleep -Seconds 6
}

# --- STAGE 2: AI INFERENCE ---
function Start-Inference {
    Write-Header "STAGE 2 - AI INFERENCE"
    Start-Container @(
        "vllm",                        # Ollama inference         :8001
        "nr-ollama",                   # Ollama NuRaven           :11435
        "neurocentricai-llm",          # NeuroCentricAI LLM       :8765
        "neurocentricai-training-api"  # Training API             :8010
    )
    Start-Sleep -Seconds 8
    Probe-Http "http://localhost:8001/api/tags"  "vllm (Ollama)"
    Probe-Http "http://localhost:8765/health"    "neurocentricai-llm"
    Probe-Http "http://localhost:8010/health"    "training-api"
}

# --- STAGE 3: API SERVERS ---
function Start-Apis {
    Write-Header "STAGE 3 - API SERVERS"
    Start-Container @(
        "nr-backend",                       # NuRavenCorpLLM API       :15000
        "wiseravenshare-api-prod",          # WiseRavenShare API       :10000
        "voter-alliance-app-1",             # VoterAlliance API        :18082
        "wiseravenstreamserver-server-1",   # WiseRavenStream API      :8085
        "neurocentricai-server",            # NeuroCentricAI pipeline  :5100
        "neurocentricaiserver-api-1"        # NeuroCentricAI API       :8000
    )
    Start-Sleep -Seconds 15
    Probe-Http "http://localhost:15000/api/health"              "nr-backend"
    Probe-Http "http://localhost:10000/health"                  "wiseravenshare"
    Probe-Http "http://localhost:18082/api/civic-assistant/chat" "voter-alliance"
    Probe-Http "http://localhost:8085/api/content"              "wiseravenstream"
    Probe-Http "http://localhost:5100/api/pipeline/health"      "neurocentricai-pipeline"
    Probe-Http "http://localhost:8000/health"                   "neurocentricaiserver-api"
}

# --- STAGE 4: FRONTENDS & PROXY ---
function Start-Frontends {
    Write-Header "STAGE 4 - FRONTENDS & PROXY"
    Start-Container @(
        "nr-frontend",                             # NuRaven frontend       :13000
        "nr-nginx",                                # Nginx reverse proxy    :13080/13443
        "nuravencorpllm-web-1",                    # NuRaven web UI         :8081
        "wiseravenshare-mobile-web",               # WRS mobile             :8080
        "neurocentricai-client",                   # NeuroCentricAI UI      :4173
        "voter-alliance-voter-alliance-frontend-1" # VoterAlliance frontend
    )
    Start-Sleep -Seconds 5
    Probe-Http "http://localhost:13000"  "nr-frontend"
    Probe-Http "http://localhost:8081"   "nuravencorpllm-web"
    Probe-Http "http://localhost:4173"   "neurocentricai-client"
}

# --- STAGE 5: AGENTS & TENTACLES ---
function Start-Agents {
    Write-Header "STAGE 5 - AGENTS & TENTACLES"
    Start-Container @(
        "nuravencorpllm-tentacle-wiseravenshare-1",   # WRS agent      :8101
        "nuravencorpllm-tentacle-wiseravenstream-1",  # WSS agent      :8102
        "nuravencorpllm-tentacle-voteralliance-1",    # VA agent       :8103
        "wiserraven-python-engine-dev"                # Python ML      :5001
    )
    Start-Sleep -Seconds 4
    Probe-Http "http://localhost:8101/health"  "tentacle-wiseravenshare"
    Probe-Http "http://localhost:8102/health"  "tentacle-wiseravenstream"
    Probe-Http "http://localhost:8103/health"  "tentacle-voteralliance"
}

# --- STAGE 6: CLOUDFLARE TUNNELS ---
function Start-Tunnels {
    Write-Header "STAGE 6 - CLOUDFLARE TUNNELS"
    Start-Container @(
        "neurocentricai-cloudflared",   # Beaver-nrcllm tunnel (wiserraven/NC routes)
        "nr-cloudflared"                # Beaver-nrcllm connector (nuravencorp-hub)
    )
    # wrs-Chin-007 is a Windows service - starts automatically on boot
    $svc = Get-Service "cloudflared-wrs" -ErrorAction SilentlyContinue
    if ($svc -and $svc.Status -ne "Running") {
        if (-not $DryRun) { Start-Service "cloudflared-wrs" -ErrorAction SilentlyContinue }
        Write-Host "  [START] cloudflared-wrs Windows service" -ForegroundColor Green
    } elseif ($svc) {
        Write-Host "  [OK] cloudflared-wrs  (already running)" -ForegroundColor DarkGray
    }

    Start-Sleep -Seconds 8
    Write-Header "TUNNEL HEALTH CHECKS"
    Probe-Http "https://api.wiseravenshare.com/health"        "api.wiseravenshare.com"
    Probe-Http "https://api.wiserraven.com/api/health"        "api.wiserraven.com"
    Probe-Http "https://api.wise-ravens.com/api/health"       "api.wise-ravens.com"
    Probe-Http "https://api.wiseravenstream.com/api/content"  "api.wiseravenstream.com"
    Probe-Http "https://llm.wise-ravens.com/api/tags"         "llm.wise-ravens.com"
    Probe-Http "https://training.wise-ravens.com/health"      "training.wise-ravens.com"
}

# --- SUMMARY ---
function Show-Summary {
    Write-Header "RUNNING CONTAINERS"
    docker ps --format "table {{.Names}}\t{{.Status}}\t{{.Ports}}"
}

# =============================================================================
# MAIN
# =============================================================================

Write-Host ""
Write-Host "NuRavenCorp Service Startup" -ForegroundColor Magenta
Write-Host "Stage: $Stage  |  DryRun: $DryRun" -ForegroundColor DarkGray

switch ($Stage) {
    "databases" { Start-Databases }
    "inference" { Start-Inference }
    "apis"      { Start-Apis }
    "frontends" { Start-Frontends }
    "agents"    { Start-Agents }
    "tunnels"   { Start-Tunnels }
    "all" {
        Start-Databases
        Start-Inference
        Start-Apis
        Start-Frontends
        Start-Agents
        Start-Tunnels
        Show-Summary
    }
}

Write-Host ""
Write-Host "Done." -ForegroundColor Green