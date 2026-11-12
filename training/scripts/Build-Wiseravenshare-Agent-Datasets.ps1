Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = "G:\NuRavenCorpLLM"
$pythonExe = "C:\Python314\python.exe"

Push-Location $repoRoot
try {
    & $pythonExe ".\prepare_wiseravenshare_agent_dataset.py" `
        --out-dir ".\data\finetune_wiseravenshare_agent" `
        --total 6000

    & $pythonExe ".\build_mistake_replay_dataset.py" `
        --reports-glob ".\eval\reports\eval-report-*.json" `
        --out-dir ".\data\finetune_wiseravenshare_agent_mistakes"

    Write-Host "Datasets built:"
    Write-Host "  .\data\finetune_wiseravenshare_agent\combined_train.jsonl"
    Write-Host "  .\data\finetune_wiseravenshare_agent_mistakes\combined_train.jsonl"
}
finally {
    Pop-Location
}

