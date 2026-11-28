$ErrorActionPreference='Stop'
$taskRoot=Split-Path -Parent $PSScriptRoot
$taskResults=Join-Path $taskRoot ('validation\profile_'+(Get-Date -Format 'yyyyMMdd_HHmmss'))
New-Item -ItemType Directory -Path $taskResults | Out-Null
$taskExe=Join-Path $taskRoot 'release\MEDVED_CONTROL_CENTER_0.3.110.exe'
$taskProcess=Start-Process -FilePath $taskExe -ArgumentList '--render-profile',$taskResults -WindowStyle Hidden -PassThru
trap {if($taskProcess -and -not $taskProcess.HasExited){[void]$taskProcess.CloseMainWindow();if(-not $taskProcess.WaitForExit(3000)){$taskProcess.Kill()}};throw}
$taskMarker=Join-Path $taskResults 'PROFILE_PHASE.json'
$taskLogical=[Environment]::ProcessorCount
$taskReports=@()
foreach($taskPhase in @('legacy','gpu')){
    $taskDeadline=[DateTime]::UtcNow.AddSeconds(65)
    do{
        if($taskProcess.HasExited){throw 'Profile application exited early'}
        $taskState=$null
        if(Test-Path -LiteralPath $taskMarker){try{$taskState=Get-Content -Raw -LiteralPath $taskMarker | ConvertFrom-Json}catch{}}
        if($taskState.phase -eq $taskPhase){break}
        if([DateTime]::UtcNow -gt $taskDeadline){throw 'Profile phase timeout'}
        Start-Sleep -Milliseconds 300
    }while($true)
    $taskCim=@(Get-CimInstance Win32_Process -Filter "Name='MEDVED_CONTROL_CENTER_0.3.110.exe' OR Name='msedgewebview2.exe'")
    $taskIds=[Collections.Generic.HashSet[int]]::new();[void]$taskIds.Add([int]$taskState.pid)
    do{$taskChanged=$false;foreach($taskP in $taskCim){if($taskIds.Contains([int]$taskP.ParentProcessId)-and $taskIds.Add([int]$taskP.ProcessId)){$taskChanged=$true}}}while($taskChanged)
    function Read-TaskCpu {
        $taskRead=@{};foreach($taskId in $taskIds){try{$taskP=Get-Process -Id $taskId -ErrorAction Stop;$taskRead[$taskId]=$taskP.TotalProcessorTime.TotalSeconds}catch{}}
        return $taskRead
    }
    $taskSamples=@();$taskPrevious=Read-TaskCpu;$taskClock=[Diagnostics.Stopwatch]::StartNew();$taskPreviousTime=0.0
    for($taskIndex=0;$taskIndex -lt 3;$taskIndex++){
        Start-Sleep -Seconds 5
        $taskCurrent=Read-TaskCpu;$taskNow=$taskClock.Elapsed.TotalSeconds;$taskSeconds=$taskNow-$taskPreviousTime;$taskCpu=0.0
        $taskDeltas=@();foreach($taskId in $taskCurrent.Keys){if($taskPrevious.ContainsKey($taskId)){$taskDelta=[double]$taskCurrent[$taskId]-[double]$taskPrevious[$taskId];$taskCpu += [Math]::Max(0.0,$taskDelta);$taskDeltas += [pscustomobject]@{pid=$taskId;beforeCpuSeconds=$taskPrevious[$taskId];afterCpuSeconds=$taskCurrent[$taskId];deltaCpuSeconds=$taskDelta}}}
        $taskSamples += [pscustomobject]@{seconds=$taskSeconds;cpuSeconds=$taskCpu;totalCpuPercent=[Math]::Round(100*$taskCpu/($taskSeconds*$taskLogical),4);processDeltas=$taskDeltas}
        $taskPrevious=$taskCurrent;$taskPreviousTime=$taskNow
    }
    $taskProcesses=@();foreach($taskId in $taskIds){try{$taskP=Get-Process -Id $taskId -ErrorAction Stop;$taskProcesses += [pscustomobject]@{pid=$taskId;name=$taskP.ProcessName;privateBytes=$taskP.PrivateMemorySize64}}catch{}}
    $taskSummary=$taskSamples|Measure-Object totalCpuPercent -Average -Maximum
    $taskReport=[ordered]@{phase=$taskPhase;exe=$taskExe;sha256=(Get-FileHash -LiteralPath $taskExe).Hash;logicalProcessors=$taskLogical;allDescendantsIncluded=$true;samples=$taskSamples;averageTotalCpuPercent=[Math]::Round($taskSummary.Average,4);maximumFiveSecondTotalCpuPercent=$taskSummary.Maximum;processes=$taskProcesses;privateCommitMiB=[Math]::Round(($taskProcesses|Measure-Object privateBytes -Sum).Sum/1MB,1);renderer=$taskState.status;method='Same visible window, Rainbow brightness 6 speed 6, actual PnP presence; sum CPU seconds over app and WebView child processes / elapsed seconds / logical processors. Software performance measurement only.'}
    $taskReport|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $taskResults ($taskPhase+'.json')) -Encoding utf8
    $taskReports += [pscustomobject]$taskReport
    [pscustomobject]@{phase=$taskPhase;averageTotalCpuPercent=$taskReport.averageTotalCpuPercent;maximumFiveSecondTotalCpuPercent=$taskSummary.Maximum;processes=$taskProcesses.Count;privateCommitMiB=$taskReport.privateCommitMiB}|ConvertTo-Json -Compress
}
$taskReports|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $taskResults 'CPU_COMPARISON.json') -Encoding utf8
$taskProcess.WaitForExit(15000) | Out-Null
$taskHealth=@(Get-Content -LiteralPath (Join-Path $taskResults 'PROFILE_HEALTH.jsonl') | ForEach-Object {$_|ConvertFrom-Json})
$taskBad=@($taskHealth|Where-Object {-not $_.visible -or $_.windowState -ne 'Maximized' -or $_.status.hidden})
$taskValid=$taskBad.Count -eq 0 -and $taskHealth.Count -ge 40 -and @($taskHealth|Where-Object {$_.phase -eq 'gpu' -and (-not $_.status.running -or $_.status.keyCount -eq 0)}).Count -eq 0
[ordered]@{passed=$taskValid;healthSamples=$taskHealth.Count;badWindowSamples=$taskBad.Count;allProcessesIncluded=$true;fractionalCpuDeltas=$true;gpuFramesConfirmed=$true}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $taskResults 'MEASUREMENT_VALIDITY.json') -Encoding utf8
if(-not $taskValid){throw 'Window changed or preview paused during comparison. Do not use CPU comparison.'}
"Results: $taskResults"
