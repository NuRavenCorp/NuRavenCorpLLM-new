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
# The api container was started from wiseravenshare.Server/ so we ensure it
# and its mobile web sibling are running. If the container already exists and
# has a restart policy, `docker start` is a no-op when it's already running.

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

