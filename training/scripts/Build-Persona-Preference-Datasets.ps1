Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = "G:\NuRavenCorpLLM"
$pythonExe = "C:\Python314\python.exe"

Push-Location $repoRoot
try {
    & $pythonExe ".\prepare_persona_sft_dataset.py" `
        --out-dir ".\data\finetune_persona_sft" `
        --total 2400
    if ($LASTEXITCODE -ne 0) { throw "prepare_persona_sft_dataset.py failed with exit code $LASTEXITCODE" }

    & $pythonExe ".\build_preference_alignment_dataset.py" `
        --reports-glob ".\eval\reports\eval-report-*.json" `
        --persona-sft-jsonl ".\data\finetune_persona_sft\combined_train.jsonl" `
        --out-dir ".\data\finetune_persona_preference"
    if ($LASTEXITCODE -ne 0) { throw "build_preference_alignment_dataset.py failed with exit code $LASTEXITCODE" }

    Write-Host "Datasets built:"
    Write-Host "  .\data\finetune_persona_sft\combined_train.jsonl"
    Write-Host "  .\data\finetune_persona_preference\combined_train.jsonl"
}
finally {
    Pop-Location
}
