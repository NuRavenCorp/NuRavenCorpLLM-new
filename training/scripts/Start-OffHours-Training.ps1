Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = "G:\NuRavenCorpLLM"
$pythonExe = "C:\Python314\python.exe"
$outputDir = ".\qwen-coder-rtx4000-practical"
$maxSteps = 500
$scriptPath = ".\train_coder_qlora.py"
$logDir = Join-Path $repoRoot "training\logs"

# CUDA 13.5 / RTX 4000 Turing — set before spawning python subprocess
$env:CUDA_PATH             = 'C:\Program Files\NVIDIA GPU Computing Toolkit\CUDA\v13.5'
$env:CUDA_HOME             = 'C:\Program Files\NVIDIA GPU Computing Toolkit\CUDA\v13.5'
$env:TORCH_CUDA_ARCH_LIST  = '7.5'
$env:BNB_CUDA_VERSION      = '135'
$env:CUDA_VISIBLE_DEVICES  = '0'
$env:PATH                  = "$($env:CUDA_PATH)\bin;$($env:CUDA_PATH)\libnvvp;$($env:PATH)"

New-Item -ItemType Directory -Path $logDir -Force | Out-Null

function Get-LatestCheckpointPath {
    param(
        [Parameter(Mandatory = $true)]
        [string]$AbsoluteOutputDir
    )

    if (-not (Test-Path $AbsoluteOutputDir)) {
        return $null
    }

    $checkpoints = @(
        Get-ChildItem -Path $AbsoluteOutputDir -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^checkpoint-(\d+)$' } |
        Sort-Object { [int]($_.Name -replace '^checkpoint-', '') } -Descending
    )

    if (-not $checkpoints -or $checkpoints.Count -eq 0) {
        return $null
    }

    return $checkpoints[0].FullName
}

function Get-IsTrainingComplete {
    param(
        [Parameter(Mandatory = $true)]
        [string]$AbsoluteOutputDir
    )

    $latestCheckpoint = Get-LatestCheckpointPath -AbsoluteOutputDir $AbsoluteOutputDir
    if (-not $latestCheckpoint) {
        return $false
    }

    $statePath = Join-Path $latestCheckpoint "trainer_state.json"
    if (-not (Test-Path $statePath)) {
        return $false
    }

    $state = Get-Content -Path $statePath -Raw | ConvertFrom-Json
    return ($state.global_step -ge $state.max_steps)
}

function Get-ExistingTrainingProcess {
    return Get-CimInstance Win32_Process |
        Where-Object {
            $_.Name -match '^python(\.exe)?$' -and
            $_.CommandLine -match 'train_coder_qlora\.py' -and
            $_.CommandLine -match 'qwen-coder-rtx4000-practical'
        } |
        Select-Object -First 1
}

$absoluteOutputDir = Join-Path $repoRoot ($outputDir -replace '^\.\\', '')
if (Get-IsTrainingComplete -AbsoluteOutputDir $absoluteOutputDir) {
    Add-Content -Path (Join-Path $logDir "offhours-scheduler.log") -Value "$(Get-Date -Format o) already complete; no launch needed."
    exit 0
}

$existing = Get-ExistingTrainingProcess
if ($null -ne $existing) {
    Add-Content -Path (Join-Path $logDir "offhours-scheduler.log") -Value "$(Get-Date -Format o) already running pid=$($existing.ProcessId); no launch needed."
    exit 0
}

$latestCheckpoint = Get-LatestCheckpointPath -AbsoluteOutputDir $absoluteOutputDir
$timeStamp = Get-Date -Format "yyyyMMdd-HHmmss"
$stdoutLog = Join-Path $logDir "offhours-train-$timeStamp.stdout.log"
$stderrLog = Join-Path $logDir "offhours-train-$timeStamp.stderr.log"

$args = @(
    "-u",
    $scriptPath,
    "--output-dir", $outputDir,
    "--max-steps", "$maxSteps",
    "--allow-cpu-offload"
)

if ($latestCheckpoint) {
    $args += @("--resume-from", $latestCheckpoint)
}

Start-Process -FilePath $pythonExe -ArgumentList $args -WorkingDirectory $repoRoot -RedirectStandardOutput $stdoutLog -RedirectStandardError $stderrLog -WindowStyle Hidden
Add-Content -Path (Join-Path $logDir "offhours-scheduler.log") -Value "$(Get-Date -Format o) started training; stdout=$stdoutLog stderr=$stderrLog"
