param(
    [switch]$SkipBaseTrain,
    [string]$ModelId = "Qwen/Qwen2.5-Coder-7B-Instruct",
    [int]$MaxSteps = 1000
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = "G:\NuRavenCorpLLM"
$pythonExe = "C:\Python314\python.exe"
$baseTrainScript = ".\train.py"
$outputDir = ".\qwen-agent-wiseravenshare"
$datasetPath = ".\data\finetune_wiseravenshare_agent\combined_train.jsonl"
$mistakePath = ".\data\finetune_wiseravenshare_agent_mistakes\combined_train.jsonl"
Push-Location $repoRoot
try {
    & ".\training\scripts\Build-Wiseravenshare-Agent-Datasets.ps1"
    if ($LASTEXITCODE -ne 0) { throw "Dataset build failed with exit code $LASTEXITCODE" }

    if (-not $SkipBaseTrain) {
        Write-Host "Running base pretraining via train.py..."
        & $pythonExe $baseTrainScript
        if ($LASTEXITCODE -ne 0) { throw "train.py failed with exit code $LASTEXITCODE" }
    }

    $args = @(
        ".\train_coder_qlora.py",
        "--model-id", $ModelId,
        "--dataset-id", $datasetPath,
        "--output-dir", $outputDir,
        "--max-steps", "$MaxSteps",
        "--max-seq-len", "768",
        "--grad-accum", "8",
        "--allow-cpu-offload"
    )

    if (Test-Path $mistakePath) {
        $mistakeFile = Get-Item $mistakePath
        if ($mistakeFile.Length -gt 5) {
            $args += @("--mistake-dataset", $mistakePath, "--mistake-multiplier", "4")
        }
    }

    & $pythonExe @args
    if ($LASTEXITCODE -ne 0) { throw "train_coder_qlora.py failed with exit code $LASTEXITCODE" }
}
finally {
    Pop-Location
}
