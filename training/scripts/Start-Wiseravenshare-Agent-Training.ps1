param(
    [string]$DatasetIdOrPath = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = "G:\NuRavenCorpLLM"
$pythonExe = "C:\Python314\python.exe"
$datasetScript = ".\prepare_wiseravenshare_agent_dataset.py"
$mistakeReplayScript = ".\build_mistake_replay_dataset.py"
$trainScript = ".\train_coder_qlora.py"
$datasetPath = ".\data\finetune_wiseravenshare_agent\combined_train.jsonl"
$mistakeDatasetPath = ".\data\finetune_wiseravenshare_agent_mistakes\combined_train.jsonl"
$outputDir = ".\qwen-agent-wiseravenshare"
$maxSteps = 1000
$logDir = Join-Path $repoRoot "training\logs"

New-Item -ItemType Directory -Path $logDir -Force | Out-Null

Push-Location $repoRoot
try {
    $datasetForTraining = $datasetPath
    if ([string]::IsNullOrWhiteSpace($DatasetIdOrPath)) {
        & $pythonExe $datasetScript --out-dir ".\data\finetune_wiseravenshare_agent" --total 6000
    }
    else {
        if ((Test-Path $DatasetIdOrPath) -and (Get-Item $DatasetIdOrPath).PSIsContainer) {
            Write-Host "Using external dataset directory: $DatasetIdOrPath"
        }
        elseif (Test-Path $DatasetIdOrPath) {
            Write-Host "Using external dataset file: $DatasetIdOrPath"
        }
        else {
            Write-Host "Using HuggingFace dataset id: $DatasetIdOrPath"
        }
        $datasetForTraining = $DatasetIdOrPath
    }

    & $pythonExe $mistakeReplayScript --reports-glob ".\eval\reports\eval-report-*.json" --out-dir ".\data\finetune_wiseravenshare_agent_mistakes"

    $timeStamp = Get-Date -Format "yyyyMMdd-HHmmss"
    $stdoutLog = Join-Path $logDir "wiseravenshare-agent-train-$timeStamp.stdout.log"
    $stderrLog = Join-Path $logDir "wiseravenshare-agent-train-$timeStamp.stderr.log"

    $args = @(
        "-u",
        $trainScript,
        "--dataset-id", $datasetForTraining,
        "--output-dir", $outputDir,
        "--max-steps", "$maxSteps",
        "--max-seq-len", "768",
        "--grad-accum", "8",
        "--brain-region", "prefrontal_cortex",
        "--brain-function", "agent_orchestration",
        "--allow-cpu-offload"
    )

    if (Test-Path $mistakeDatasetPath) {
        $mistakeFile = Get-Item $mistakeDatasetPath
        if ($mistakeFile.Length -gt 5) {
            $args += @(
                "--mistake-dataset", $mistakeDatasetPath,
                "--mistake-multiplier", "4"
            )
        }
    }

    Start-Process -FilePath $pythonExe -ArgumentList $args -WorkingDirectory $repoRoot -RedirectStandardOutput $stdoutLog -RedirectStandardError $stderrLog -WindowStyle Hidden
    Write-Host "Started training. stdout=$stdoutLog stderr=$stderrLog"
}
finally {
    Pop-Location
}
