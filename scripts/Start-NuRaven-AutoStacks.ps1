$ErrorActionPreference = "Stop"

$repoRoot = "G:\NuRavenCorpLLM"
$composeFiles = @(
    "docker-compose.crosssite.yml",
    "docker-compose.vllm.yml"
)

foreach ($compose in $composeFiles) {
    $path = Join-Path $repoRoot $compose
    if (-not (Test-Path $path)) {
        continue
    }

    Write-Host "Starting stack from $path"
    docker compose -f $path up -d
}

# ── WiseRavenShare full stack ──────────────────────────────────────────────
# Delegate to the canonical wiseravenshare startup script which handles both
# "already running" (no-op), "stopped" (docker start), and
# "container missing" (full docker run with all required env vars) cases.

$wrsScript = 'E:\NuRavenCorp\wiseravenshare\scripts\Start-WiseRavenShare-Api-Prod.ps1'
if (Test-Path $wrsScript) {
    Write-Host "Starting WiseRavenShare API via dedicated script..."
    & $wrsScript
} else {
    # Fallback: simple docker start for containers that already exist
    $wrsContainers = @(
        "wiseravenshare-api-prod",
        "wiseravenshare-mobile-web"
    )
    foreach ($name in $wrsContainers) {
        $state = docker inspect --format '{{.State.Status}}' $name 2>&1
        if ($LASTEXITCODE -ne 0) {
            Write-Warning "Container $name not found — skipping (run docker compose up manually in its directory first)"
            continue
        }
        if ($state -ne "running") {
            Write-Host "Starting stopped container: $name"
            docker start $name
        } else {
            Write-Host "$name is already running"
        }
    }
}

# Mobile web (SPA/nginx) — always a simple start
$mobileState = docker inspect --format '{{.State.Status}}' 'wiseravenshare-mobile-web' 2>&1
if ($LASTEXITCODE -eq 0 -and $mobileState -ne "running") {
    Write-Host "Starting wiseravenshare-mobile-web..."
    docker start wiseravenshare-mobile-web
}

