param([Parameter(Mandatory=$true)][string]$Results)
$ErrorActionPreference='Stop'
$taskRoot=Split-Path -Parent $PSScriptRoot
$taskBaselinePath=Join-Path $taskRoot 'validation\performance_baseline\PERFORMANCE_CHECKS.json'
$taskBaseline=Get-Content -Raw -LiteralPath $taskBaselinePath | ConvertFrom-Json
$taskCurrent=Get-Content -Raw -LiteralPath (Join-Path $Results 'PERFORMANCE_CHECKS.json') | ConvertFrom-Json
if(-not $taskBaseline.passed -or -not $taskCurrent.passed){throw 'Performance checks did not pass'}
$taskRows=@()
foreach($taskOld in $taskBaseline.measurements){
    $taskNew=$taskCurrent.measurements | Where-Object {$_.effect -eq $taskOld.effect -and $_.direction -eq $taskOld.direction}
    if(@($taskNew).Count -ne 1){throw 'Performance comparison workload mismatch'}
    $taskRows += [ordered]@{effect=$taskOld.effect;direction=$taskOld.direction;keys=$taskNew.keys;beforeMedianMs=$taskOld.medianMs;afterMedianMs=$taskNew.medianMs;speedup=[math]::Round($taskOld.medianMs/$taskNew.medianMs,2);beforeGeometryReadsPerApply=$taskOld.geometryReadsPerApply;afterGeometryReadsPerApply=$taskNew.geometryReadsPerApply}
}
$taskReport=[ordered]@{version='0.3.6';parent='0.3.3';provenance='EMBEDDED_WEBVIEW_CPU_TIME_AND_KEY_GEOMETRY_READS_NOT_FPS';samplesPerWorkload=7;baseline=$taskBaselinePath;current=(Join-Path $Results 'PERFORMANCE_CHECKS.json');workloads=$taskRows;runtimeOverridesSha256=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'performance.js')).Hash.ToLowerInvariant()}
$taskReport | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $Results 'PERFORMANCE_COMPARISON.json') -Encoding utf8
$taskRgbPath=Join-Path $Results 'RGB_PRESERVATION.json'
$taskRgb=Get-Content -Raw -LiteralPath $taskRgbPath | ConvertFrom-Json
$taskRgb | Add-Member -Force NoteProperty runtime_optimization_overrides 'Rainbow geometry batching; memoized color controls; hidden-schema animation scheduling. Original engine source and CSS remain embedded.'
$taskRgb | Add-Member -Force NoteProperty runtime_overrides_sha256 $taskReport.runtimeOverridesSha256
$taskRgb | Add-Member -Force NoteProperty radar_mix_override 'Per-key Radar head/trail CSS specificity corrected; original effect colors and timing preserved.'
$taskRgb | Add-Member -Force NoteProperty radar_mix_override_sha256 (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'radar-mix.js')).Hash.ToLowerInvariant()
$taskRgb | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $taskRgbPath -Encoding utf8
