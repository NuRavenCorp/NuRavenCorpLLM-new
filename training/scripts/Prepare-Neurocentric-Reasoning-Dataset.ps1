Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = "G:\NuRavenCorpLLM"
$pythonExe = "C:\Python314\python.exe"

Push-Location $repoRoot
try {
    & $pythonExe ".\prepare_neurocentric_reasoning_dataset.py" `
        --source-dir ".\Reasoning" `
        --out-dir ".\data\finetune_neurocentric_reasoning" `
        --val-split 0.05

    Write-Host "Dataset prepared:"
    Write-Host "  .\data\finetune_neurocentric_reasoning\combined_train.jsonl"
    Write-Host "  .\data\finetune_neurocentric_reasoning\combined_val.jsonl"
}
finally {
    Pop-Location
}
