# Deploy Gideon UI to Cloudflare
# Usage: .\Deploy-Gideon.ps1 [-Environment production]

param(
    [string]$Environment = "staging"
)

$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$ClientDir = Join-Path $ScriptDir "nuravencorpllm.client"
$WorkerDir = Join-Path $ScriptDir "cloudflare\gideon-ui"

Write-Host "🚀 Deploying Gideon UI to $Environment" -ForegroundColor Green
Write-Host ""

# Step 1: Build the client
Write-Host "📦 Building client..." -ForegroundColor Cyan
Push-Location $ClientDir
npm install
npm run build
Pop-Location
Write-Host "✓ Client built successfully" -ForegroundColor Green
Write-Host ""

# Step 2: Deploy to Cloudflare
Write-Host "☁️  Deploying to Cloudflare..." -ForegroundColor Cyan
Push-Location $WorkerDir

if ($Environment -eq "production") {
    wrangler deploy --env production
} else {
    wrangler deploy
}

Pop-Location
Write-Host "✓ Cloudflare deployment complete" -ForegroundColor Green
Write-Host ""

# Step 3: Verify deployment
Write-Host "🔍 Verifying deployment..." -ForegroundColor Cyan
Start-Sleep -Seconds 2

try {
    $response = Invoke-WebRequest -Uri "https://gideon.wiseraven.org/" -Method Head -MaximumRedirection 0 -SkipHttpErrorCheck
    if ($response.StatusCode -eq 200 -or $response.StatusCode -eq 301) {
        Write-Host "✓ Gideon UI is live at https://gideon.wiseraven.org/" -ForegroundColor Green
    } else {
        Write-Host "⚠️  Received status code $($response.StatusCode)" -ForegroundColor Yellow
    }
} catch {
    Write-Host "ℹ️  Could not verify deployment immediately. Check Cloudflare dashboard." -ForegroundColor Yellow
}

Write-Host ""
Write-Host "✅ Deployment successful!" -ForegroundColor Green
