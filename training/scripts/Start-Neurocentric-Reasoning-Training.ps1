Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = "G:\NuRavenCorpLLM"
$pythonExe = "C:\Python314\python.exe"
$prepareScript = ".\prepare_neurocentric_reasoning_dataset.py"
$trainScript = ".\train_coder_qlora.py"
$datasetPath = ".\data\finetune_neurocentric_reasoning\combined_train.jsonl"
$outputDir = ".\qwen-neurocentric-reasoning"
$maxSteps = 800
$logDir = Join-Path $repoRoot "training\logs"

New-Item -ItemType Directory -Path $logDir -Force | Out-Null

Push-Location $repoRoot
try {
    & $pythonExe $prepareScript --source-dir ".\Reasoning" --out-dir ".\data\finetune_neurocentric_reasoning" --val-split 0.05

    $timeStamp = Get-Date -Format "yyyyMMdd-HHmmss"
    $stdoutLog = Join-Path $logDir "neurocentric-reasoning-train-$timeStamp.stdout.log"
    $stderrLog = Join-Path $logDir "neurocentric-reasoning-train-$timeStamp.stderr.log"

    $args = @(
        "-u",
        $trainScript,
        "--dataset-id", $datasetPath,
        "--output-dir", $outputDir,
        "--max-steps", "$maxSteps",
        "--max-seq-len", "1024",
        "--grad-accum", "8",
        "--brain-region", "prefrontal_cortex",
        "--brain-function", "reasoning",
        "--allow-cpu-offload"
    )

    Start-Process -FilePath $pythonExe -ArgumentList $args -WorkingDirectory $repoRoot -RedirectStandardOutput $stdoutLog -RedirectStandardError $stderrLog -WindowStyle Hidden
    Write-Host "Started training. stdout=$stdoutLog stderr=$stderrLog"
}
finally {
    Pop-Location
}
