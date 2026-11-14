param(
    [string]$ModelId = "Qwen/Qwen2.5-0.5B-Instruct",
    [int]$MaxSteps = 20
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = "G:\NuRavenCorpLLM"
$pythonExe = "C:\Python314\python.exe"
$datasetPath = ".\data\finetune_persona_preference\combined_train.jsonl"
$outputDir = ".\qwen-persona-preference-smoke"

Push-Location $repoRoot
try {
    & ".\training\scripts\Build-Persona-Preference-Datasets.ps1"
    if ($LASTEXITCODE -ne 0) { throw "Dataset build failed with exit code $LASTEXITCODE" }

    & $pythonExe ".\train_preference_orpo.py" `
        --model-id $ModelId `
        --preference-dataset $datasetPath `
        --output-dir $outputDir `
        --max-steps $MaxSteps `
        --max-seq-len 512
    if ($LASTEXITCODE -ne 0) { throw "Preference smoke run failed with exit code $LASTEXITCODE" }
}
finally {
    Pop-Location
}

