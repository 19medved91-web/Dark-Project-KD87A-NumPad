param([Parameter(Mandatory=$true)][string]$Results)
$ErrorActionPreference='Stop'
$taskRoot=Split-Path -Parent $PSScriptRoot
$taskExe=Join-Path $taskRoot 'release\MEDVED_CONTROL_CENTER_0.3.110.exe'
$taskBinary=[Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($taskExe))
$taskChecks=[ordered]@{}
foreach($taskType in @('WindowsLightingBridge','DriverNative','DriverLightingSnapshot','BridgeAbiChecks','LightingStateBus')){
    $taskChecks['removed_type_'+$taskType]= -not $taskBinary.Contains($taskType)
}
$taskAssembly=[Reflection.Assembly]::LoadFile($taskExe)
$taskResources=$taskAssembly.GetManifestResourceNames()
$taskChecks.old_frame_resources_absent=@($taskResources | Where-Object {$_ -match 'bridge-tests|driver-frame'}).Count -eq 0
$taskChecks.windows_switch_check_embedded=$taskResources -contains 'windows-switch-tests.js'
$taskChecks.no_script_bundle_resource= -not ($taskResources -contains 'drivers.zip')
$taskChecks.compiled_identity_helper_present=$taskBinary.Contains('KeyboardIdentityNative') -and $taskBinary.Contains('IdentityWire')
$taskInstaller=Join-Path $taskRoot 'installer'
$taskChecks.no_lighting_driver_files= -not (Test-Path -LiteralPath $taskInstaller)
if(Test-Path -LiteralPath $taskInstaller){$taskChecks.no_lighting_driver_files=@(Get-ChildItem -LiteralPath $taskInstaller -Recurse -File|Where-Object {$_.Name -match 'MedvedLighting|\.sys$'}).Count -eq 0}
$taskDriverSource=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'DriverSetup.cs'))
$taskHostSource=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Program.cs'))
$taskChecks.removed_installer_and_polling_absent= -not ($taskDriverSource+$taskHostSource -match '\b(?:VerifySignature|EnsureNodes|RefreshLighting)\s*\(|lightingTimer|MedvedLighting')
$taskChecks.button_installs_identity_only=($taskDriverSource -match 'selection!=1') -and $taskDriverSource.Contains('KeyboardIdentityNative.SetFriendlyName') -and -not ($taskDriverSource -match 'TimeSync|NumPresence|NUM_Presence|CreateService|New-Service')
$taskChecks.no_external_setup_locations= -not ($taskDriverSource -match 'SpecialFolder.ProgramFiles|ProgramData|CommonApplicationData|AppData|powershell|\.ps1')
$taskPrivileged=$taskDriverSource.Substring($taskDriverSource.IndexOf('private static async Task<int> RunIdentity'))
$taskChecks.elevated_helper_never_writes_files= -not ($taskPrivileged -match 'File\.|Directory\.|Process\.|Assembly\.')
$taskChecks.backup_before_apply=$taskDriverSource.IndexOf('file.Flush(true)') -lt $taskDriverSource.IndexOf('kind="apply"')
$taskLcdSource=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'MainWindow.LegacyLcd.cs'))
$taskServiceSource=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'MainWindow.Service.cs'))
$taskChecks.cc_owns_lcd_synchronization=$taskLcdSource.Contains('new LegacyLcd.LcdSync') -and $taskLcdSource.Contains('NumPresence') -and $taskServiceSource.Contains('StopLegacyLcd')
$taskPassed=@($taskChecks.Values|Where-Object {-not $_}).Count -eq 0
[ordered]@{passed=$taskPassed;checks=$taskChecks;exeSha256=(Get-FileHash -LiteralPath $taskExe).Hash.ToLowerInvariant();systemInstallPerformed=$false} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $Results 'OLD_PATH_REMOVAL_CHECKS.json') -Encoding utf8
if(-not $taskPassed){throw 'Old driver removal verification failed'}
