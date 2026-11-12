Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = "G:\NuRavenCorpLLM"
$logDir = Join-Path $repoRoot "training\logs"
New-Item -ItemType Directory -Path $logDir -Force | Out-Null

$targets = Get-CimInstance Win32_Process |
    Where-Object {
        $_.Name -match '^python(\.exe)?$' -and
        $_.CommandLine -match 'train_coder_qlora\.py' -and
        $_.CommandLine -match 'qwen-coder-rtx4000-practical'
    }

if (-not $targets) {
    Add-Content -Path (Join-Path $logDir "offhours-scheduler.log") -Value "$(Get-Date -Format o) stop requested; no matching process found."
    exit 0
}

foreach ($proc in $targets) {
    Stop-Process -Id $proc.ProcessId -Force
    Add-Content -Path (Join-Path $logDir "offhours-scheduler.log") -Value "$(Get-Date -Format o) stopped pid=$($proc.ProcessId)."
}
