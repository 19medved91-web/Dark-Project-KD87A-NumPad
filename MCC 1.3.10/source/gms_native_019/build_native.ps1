$ErrorActionPreference='Stop'
$taskProject=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$taskOutput=Join-Path $taskProject 'assets\native\MEDVED_GMS_NATIVE_019.exe'
if(Test-Path -LiteralPath $taskOutput){throw 'GMS helper output already exists; do not silently rebuild'}
$taskWork=Join-Path $taskProject 'evidence\GMS_MODEL_0.3.127\GO_BUILD'
$taskNames=@('TEMP','TMP','GOCACHE','GOPATH','GOMODCACHE','GOENV','GOTELEMETRY','GOTOOLCHAIN','GOPROXY','GOSUMDB','CGO_ENABLED','GOOS','GOARCH')
$taskValues=@((Join-Path $taskWork 'tmp'),(Join-Path $taskWork 'tmp'),(Join-Path $taskWork 'cache'),(Join-Path $taskWork 'path'),(Join-Path $taskWork 'modules'),'off','off','local','off','off','0','windows','amd64')
$taskBefore=@{};$taskLocation=Get-Location
try{
 for($taskI=0;$taskI -lt $taskNames.Count;$taskI++){$taskName=$taskNames[$taskI];$taskBefore[$taskName]=[Environment]::GetEnvironmentVariable($taskName,'Process');[Environment]::SetEnvironmentVariable($taskName,$taskValues[$taskI],'Process')}
 foreach($taskFolder in @($taskWork,$taskValues[0],$taskValues[2],$taskValues[3],$taskValues[4])){New-Item -ItemType Directory -Path $taskFolder -Force|Out-Null}
 Set-Location -LiteralPath $PSScriptRoot
 & 'C:\Program Files\Go\bin\go.exe' build -trimpath -buildvcs=false -ldflags '-s -w' -o $taskOutput .
 if($LASTEXITCODE -ne 0){throw 'GMS native helper production compile failed'}
 $taskPin=(Get-FileHash -LiteralPath $taskOutput -Algorithm SHA256).Hash.ToLowerInvariant()
 $taskHashSource='namespace MedvedControl.Firmware { internal static class GmsNativeBuildHash { internal const string Sha256="'+$taskPin+'"; } }'
 [IO.File]::WriteAllText((Join-Path $taskProject 'source\GmsNativeBuildHash.cs'),$taskHashSource+[Environment]::NewLine,(New-Object Text.UTF8Encoding($false)))
 Get-FileHash -LiteralPath $taskOutput -Algorithm SHA256
}finally{Set-Location -LiteralPath $taskLocation;foreach($taskName in $taskNames){[Environment]::SetEnvironmentVariable($taskName,$taskBefore[$taskName],'Process')}}
