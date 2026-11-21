<#
.SYNOPSIS
    Launch all 12 WiseRavenShare engagement bots.

.DESCRIPTION
    Sets environment variables and starts the async bot engine.
    Copy this file to bots\.env.ps1 and customise before running.

.EXAMPLE
    .\run.ps1                     # run live
    BOT_DRY_RUN=1 .\run.ps1       # dry-run (no API calls)
#>

# ── Required ───────────────────────────────────────────────────────────────
$env:CROSS_APP_KEY  = "E4NKEO9IzU9E3L2X"   # must match NuRavenCorpLlm:CrossAppKey in backend

# ── Optional (edit to match your environment) ──────────────────────────────
$env:NURAVEN_API_BASE = "http://127.0.0.1:15000"    # NuRaven backend URL
$env:OLLAMA_BASE      = "http://127.0.0.1:11434/v1" # Ollama OpenAI-compat endpoint
$env:OLLAMA_MODEL     = "llama3.2"                  # model to use for content generation
$env:BOT_LOG_LEVEL    = "INFO"                      # DEBUG | INFO | WARNING
# $env:BOT_DRY_RUN    = "1"                         # uncomment to test without real API calls

Set-Location $PSScriptRoot

# ── Activate venv if present ───────────────────────────────────────────────
if (Test-Path "$PSScriptRoot\.venv\Scripts\Activate.ps1") {
    & "$PSScriptRoot\.venv\Scripts\Activate.ps1"
} elseif (Test-Path "$PSScriptRoot\..\venv311\Scripts\Activate.ps1") {
    & "$PSScriptRoot\..\venv311\Scripts\Activate.ps1"
}

Write-Host "Installing/verifying dependencies..." -ForegroundColor Cyan
pip install -q -r "$PSScriptRoot\requirements.txt"

Write-Host "Starting bots..." -ForegroundColor Green
python "$PSScriptRoot\engagement_bots.py"
