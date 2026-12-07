$ErrorActionPreference = 'Stop'
$taskRoot = Split-Path -Parent $PSScriptRoot
$taskExe = Join-Path $taskRoot 'release\MEDVED_CONTROL_CENTER_0.3.110.exe'
$taskResults = Join-Path $taskRoot ('validation\final_' + (Get-Date -Format 'yyyyMMdd_HHmmss'))
foreach ($taskMode in @('--self-test','--verify-restart')) {
    $taskProcess = Start-Process -FilePath $taskExe -ArgumentList $taskMode,$taskResults -WindowStyle Hidden -PassThru -Wait
    if ($taskProcess.ExitCode -ne 0) { throw "Check failed: $taskMode. See $taskResults" }
}
$taskReference = [IO.File]::ReadAllText((Join-Path $taskRoot 'reference\MEDVED_CONTROL_CENTER_DEV_0.0.16.html'))
$taskApp = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'app.html'))
function Get-TaskHash([string]$text) {
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($algorithm.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))).Replace('-','').ToLowerInvariant() }
    finally { $algorithm.Dispose() }
}
$taskCss = [regex]::Match($taskReference,'(?s)<style>.*?</style>').Value
$taskAppCss = [regex]::Match($taskApp,'(?s)<style>.*?</style>').Value
$taskRgb = [regex]::Match($taskReference,'(?s)function setColorVars.*?(?=function applyDevices)').Value
$taskAppRgb = [regex]::Match($taskApp,'(?s)function setColorVars.*?(?=function applyDevices)').Value
$taskEffects = [regex]::Match($taskReference,'const eff=.*?;').Value
$taskAppEffects = [regex]::Match($taskApp,'const eff=.*?;').Value
$taskIntegrity = [ordered]@{
    css_unchanged = ($taskCss.Length -gt 0 -and $taskCss -ceq $taskAppCss)
    rgb_engines_unchanged = ($taskRgb.Length -gt 0 -and $taskRgb -ceq $taskAppRgb)
    effect_list_unchanged = ($taskEffects.Length -gt 0 -and $taskEffects -ceq $taskAppEffects)
    reference_sha256 = (Get-FileHash -LiteralPath (Join-Path $taskRoot 'reference\MEDVED_CONTROL_CENTER_DEV_0.0.16.html')).Hash.ToLowerInvariant()
    rgb_engine_sha256 = Get-TaskHash $taskRgb
    exe_sha256 = (Get-FileHash -LiteralPath $taskExe).Hash.ToLowerInvariant()
}
$taskIntegrity | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $taskResults 'RGB_PRESERVATION.json') -Encoding utf8
if (-not ($taskIntegrity.css_unchanged -and $taskIntegrity.rgb_engines_unchanged -and $taskIntegrity.effect_list_unchanged)) { throw 'Prototype preservation check failed' }
& (Join-Path $PSScriptRoot 'write-performance-summary.ps1') -Results $taskResults
& (Join-Path $PSScriptRoot 'validate-removal.ps1') -Results $taskResults
$taskUi = Get-Content -Raw -LiteralPath (Join-Path $taskResults 'UI_CHECKS.json') | ConvertFrom-Json
$taskBrightness = Get-Content -Raw -LiteralPath (Join-Path $taskResults 'BRIGHTNESS_CHECKS.json') | ConvertFrom-Json
$taskGpu=Get-Content -Raw -LiteralPath (Join-Path $taskResults 'GPU_PREVIEW_CHECKS.json') | ConvertFrom-Json
if(-not $taskGpu.passed){throw 'GPU preview validation failed'}
$taskAllGpu=Get-Content -Raw -LiteralPath (Join-Path $taskResults 'GPU_ALL_EFFECTS_CHECKS.json')|ConvertFrom-Json
$taskLifecycle=Get-Content -Raw -LiteralPath (Join-Path $taskResults 'GPU_LIFECYCLE_CHECKS.json')|ConvertFrom-Json
if(-not $taskAllGpu.passed -or -not $taskLifecycle.passed){throw 'All-mode/lifecycle validation failed'}
"PASS: $($taskUi.checks.Count) UI, $($taskBrightness.checks.Count) brightness, $($taskGpu.checks.Count) continuous GPU, $($taskAllGpu.checks.Count) all-mode GPU, $(@($taskLifecycle.checks.PSObject.Properties).Count) lifecycle checks, native host, restart and RGB reference checks. Results: $taskResults"
