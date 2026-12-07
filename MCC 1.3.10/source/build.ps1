param([switch]$PrepareOnly,[switch]$ServerUpdate,[string]$Python='python')
$ErrorActionPreference='Stop'
$taskRoot=Split-Path -Parent $PSScriptRoot
$taskVersionMatch=[regex]::Match([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Program.cs')),'AssemblyFileVersion\("(\d+\.\d+\.\d+)\.0"\)')
if(!$taskVersionMatch.Success){throw 'Cannot determine application version from Program.cs'}
$taskBuildVersion=$taskVersionMatch.Groups[1].Value
$taskRelease=if($ServerUpdate){Join-Path $taskRoot 'server-update'}else{Join-Path $taskRoot 'release'}
if(Test-Path -LiteralPath $taskRelease){
    $taskForeignExecutables=@(Get-ChildItem -LiteralPath $taskRelease -Filter 'MEDVED_CONTROL_CENTER_*.exe' -File | Where-Object Name -ne ('MEDVED_CONTROL_CENTER_'+$taskBuildVersion+'.exe'))
    if($taskForeignExecutables.Count -ne 0){throw 'Build cancelled: release contains another application version.'}
}
$taskDeps=Join-Path $taskRoot 'deps\webview2'
$taskCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$taskLogo=Join-Path $taskRoot 'assets\medved-logo.png'
$taskEmblem=Join-Path $taskRoot 'assets\medved-emblem.png'
$taskCleanImage=Join-Path $taskRoot 'assets\kd-clean.md'
if((Get-FileHash -LiteralPath $taskCleanImage).Hash.ToLowerInvariant() -ne '7bfcf090be30dcc70178a2ff72280710163c0d0d197aa4e6e0ebcd0d812ccb32'){throw 'KD cleanup image checksum mismatch'}
$taskGmsCleanImage=Join-Path $taskRoot 'assets\kd-clean-gms.md'
if((Get-Item -LiteralPath $taskGmsCleanImage).Length -ne 228448 -or (Get-FileHash -LiteralPath $taskGmsCleanImage -Algorithm SHA256).Hash.ToLowerInvariant() -ne 'a1d9a16a0fd09490b335402c445cccae5d4aea65cdae5674d00da1f673bfce98'){throw 'GMS cleanup service image identity mismatch'}
$taskStore=Join-Path $taskRoot 'assets\store'
$taskLcdCatalog=Join-Path $taskRoot 'assets\LcdSystemResources'
$taskStoreResources=@('bear.html','base.html','clock.html','daisy.html','animation.html','theme-export.js','bear-kd.md.theme')
$taskStoreFonts=for($taskIndex=0;$taskIndex -le 20;$taskIndex++){
    $taskFontExtension=if($taskIndex -le 12){'otf'}else{'ttf'}
    'clock-font-{0:00}.{1}' -f $taskIndex,$taskFontExtension
}
if((Get-FileHash -LiteralPath $taskLogo).Hash.ToLowerInvariant() -ne 'a7ebe35acf850b3dfd19e54d01f6d1a45809ca1c1e47c69a555ba636aba1f542'){throw 'Selected transparent Russian paw logo changed'}
& $Python (Join-Path $PSScriptRoot 'assemble_ui.py') | Out-Null
if($LASTEXITCODE -ne 0){throw 'UI assembly failed'}
$taskRefs = @('System.Core.dll','System.Windows.Forms.dll','System.Drawing.dll','System.Web.Extensions.dll',"$taskDeps\lib\net462\Microsoft.Web.WebView2.Core.dll","$taskDeps\lib\net462\Microsoft.Web.WebView2.WinForms.dll")
$taskRefs += @('System.ServiceProcess.dll','System.IO.Compression.dll','Microsoft.CSharp.dll')
$taskSdk = Get-ChildItem -LiteralPath (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\UnionMetadata') -Directory |
    Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' -and [version]$_.Name -ge [version]'10.0.17763.0' -and (Test-Path -LiteralPath (Join-Path $_.FullName 'Windows.winmd')) } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if(!$taskSdk){throw 'Building Windows media controls requires Windows 10 SDK 17763 or later.'}
$taskRefs += @('System.Runtime.dll','System.Runtime.WindowsRuntime.dll',(Join-Path $taskSdk.FullName 'Windows.winmd'))
$taskExeName="MEDVED_CONTROL_CENTER_$taskBuildVersion.exe"
$taskArgs = @('/nologo','/target:winexe','/platform:x64','/optimize+','/warnaserror+','/codepage:65001',"/out:$taskRelease\$taskExeName","/win32manifest:$PSScriptRoot\app.manifest",'/main:MedvedControl.Program')
if($ServerUpdate){
    $taskArgs += '/define:SERVER_UPDATE'
    foreach($taskFile in $taskStoreResources){$taskArgs += "/resource:$taskStore\$taskFile,EmbeddedStore/$taskFile"}
    foreach($taskFile in $taskStoreFonts){$taskArgs += "/resource:$taskStore\fonts\$taskFile,EmbeddedStore/Fonts/$taskFile"}
}else{
    $taskArgs += '/define:LOCAL_DISPLAY_THEMES'
}
$taskArgs += @("/win32icon:$taskRoot\assets\medved.ico","/resource:$taskRoot\assets\medved.ico,medved.ico")
foreach ($taskRef in $taskRefs) { $taskArgs += "/reference:$taskRef" }
$taskArgs += @("/resource:$PSScriptRoot\app.html,app.html","/resource:$PSScriptRoot\selftest.js,selftest.js","/resource:$taskDeps\lib\net462\Microsoft.Web.WebView2.Core.dll,Microsoft.Web.WebView2.Core.dll","/resource:$taskDeps\lib\net462\Microsoft.Web.WebView2.WinForms.dll,Microsoft.Web.WebView2.WinForms.dll","/resource:$taskDeps\runtimes\win-x64\native\WebView2Loader.dll,WebView2Loader.dll","$PSScriptRoot\Program.cs","$PSScriptRoot\OfflinePerformanceChecks.cs","$PSScriptRoot\UsbPresence.cs")
$taskArgs += "$PSScriptRoot\MainWindow.Session.cs", "$PSScriptRoot\MainWindow.Graphics.cs"
$taskArgs += "$PSScriptRoot\MainWindow.WindowLayout.cs"
$taskArgs += "$PSScriptRoot\MainWindow.KdDetection.cs", "$PSScriptRoot\KdFlashIdentity.cs"
$taskArgs += "$PSScriptRoot\MainWindow.Startup.cs"
$taskArgs += "$PSScriptRoot\WindowsApplicationKeys.cs"
$taskArgs += "$PSScriptRoot\WindowsCommandRouting.cs", "$PSScriptRoot\MainWindow.ApplicationKeys.cs"
$taskArgs += "$PSScriptRoot\WindowsBrowserCommands.cs", "$PSScriptRoot\WindowsMediaCommands.cs", "$PSScriptRoot\WindowsLaunchCommands.cs"
$taskArgs += "/resource:$taskLogo,medved-logo.png"
$taskArgs += "/resource:$taskEmblem,medved-emblem.png"
$taskArgs += "/resource:$taskCleanImage,kd-clean.md"
$taskArgs += "/resource:$taskGmsCleanImage,kd-clean-gms.md"
$taskArgs += "$PSScriptRoot\ClockAppearance.cs", "$PSScriptRoot\ScreenAnimation.cs", "$PSScriptRoot\MainWindow.Animation.cs"
$taskArgs += "/resource:$PSScriptRoot\brightness-tests.js,brightness-tests.js"
$taskArgs += @("$PSScriptRoot\PhysicalKeyboard.cs","/resource:$PSScriptRoot\physical-key-tests.js,physical-key-tests.js")
$taskArgs += @("$PSScriptRoot\DriverSetup.cs","$PSScriptRoot\KeyboardIdentityNative.cs","$PSScriptRoot\IdentityWire.cs","$PSScriptRoot\DriverSetupChecks.cs","/resource:$PSScriptRoot\driver-setup-tests.js,driver-setup-tests.js")
$taskArgs += "$PSScriptRoot\LightingState.cs", "$PSScriptRoot\LightingCoordinator.cs", "$PSScriptRoot\LightingEvents.cs", "$PSScriptRoot\WindowsHidEventReader.cs", "$PSScriptRoot\MainWindow.Lighting.cs"
$taskArgs += "$PSScriptRoot\WindowsLightingSettings.cs"
$taskArgs += "$PSScriptRoot\RgbUiBridge.cs", "$PSScriptRoot\MainWindow.Rgb.cs"
$taskArgs += "$PSScriptRoot\MainWindow.GmsPair.cs", "$PSScriptRoot\GmsPairGeometry.cs", "$PSScriptRoot\PairPhaseObservation.cs"
$taskArgs += "$PSScriptRoot\MainWindow.ExitLighting.cs", "$PSScriptRoot\MainWindow.KdExitLight.cs", "$PSScriptRoot\MainWindow.NumExitLight.cs"
$taskArgs += "$PSScriptRoot\KdLayerLink.cs"
$taskArgs += "$PSScriptRoot\DirectRgbLevels.cs"
$taskArgs += "$PSScriptRoot\KdSystemSettings.cs", "$PSScriptRoot\MainWindow.SystemSettings.cs"
$taskArgs += "$PSScriptRoot\MainWindow.UpdateLinks.cs"
$taskArgs += "$PSScriptRoot\MainWindow.SoftwareUpdates.cs", "$PSScriptRoot\SoftwareUpdates.cs", "$PSScriptRoot\SoftwareUpdateInstaller.cs", "$PSScriptRoot\FirmwareUpdateVersions.cs"
$taskArgs += "$PSScriptRoot\GithubReleaseCatalog.cs"
$taskArgs += "$PSScriptRoot\StoreCatalog.cs","$PSScriptRoot\MainWindow.StoreCatalog.cs"
$taskArgs += "$PSScriptRoot\DisplayThemeLibrary.cs","$PSScriptRoot\MainWindow.DisplayThemes.cs","$PSScriptRoot\MainWindow.LocalDisplayThemes.cs"
$taskArgs += "$PSScriptRoot\InstalledThemeIndex.cs","$PSScriptRoot\KnownStoreThemes.cs"
$taskArgs += "$PSScriptRoot\MainWindow.PortableTheme.cs"
$taskArgs += "$PSScriptRoot\SoftwareUpdateInstaller.Protected.cs"
$taskArgs += "$PSScriptRoot\SoftwareUpdateInstaller.Release.cs", "$PSScriptRoot\SoftwareUpdateInstaller.CleanFiles.cs", "$PSScriptRoot\SoftwareUpdateInstaller.CleanStart.cs"
$taskArgs += "$PSScriptRoot\RgbProfileState.cs"
$taskArgs += "$PSScriptRoot\DisplayResourcesCoordinator.cs", "$PSScriptRoot\MainWindow.DisplayResources.cs", "$PSScriptRoot\MainWindow.StoreTheme.cs"
$taskArgs += "$PSScriptRoot\ThemeWindowEncoder.cs"
$taskArgs += "$PSScriptRoot\MainWindow.WindowsBrightness.cs"
$taskArgs += "$PSScriptRoot\MainWindow.WindowsAppearance.cs"
$taskArgs += "$PSScriptRoot\KdMediaCoordinator.cs", "$PSScriptRoot\MainWindow.Media.cs"
$taskArgs += "$PSScriptRoot\SelectionChecks.cs"
$taskArgs += "$PSScriptRoot\LegacyLcdDiscovery.cs"
$taskArgs += "$PSScriptRoot\LegacyLcdWire.cs"
$taskArgs += "$PSScriptRoot\LegacyLcdNotifications.cs"
$taskArgs += "$PSScriptRoot\LegacyLcdEvents.cs"
$taskArgs += "$PSScriptRoot\LegacyLcdSync.cs"
$taskArgs += "$PSScriptRoot\MainWindow.LegacyLcd.cs"
$taskArgs += "$PSScriptRoot\UsbFlashEvents.cs"
$taskArgs += "$PSScriptRoot\WindowsUsbFlash.cs"
$taskArgs += "$PSScriptRoot\UsbFlashCoordinator.cs"
$taskArgs += "$PSScriptRoot\MainWindow.UsbFlash.cs"
$taskArgs += @("$PSScriptRoot\PerformanceChecks.cs","/resource:$PSScriptRoot\performance-tests.js,performance-tests.js")
$taskArgs += @("$PSScriptRoot\RadarMixChecks.cs","/resource:$PSScriptRoot\radar-mix-tests.js,radar-mix-tests.js")
$taskArgs += "/resource:$PSScriptRoot\windows-switch-tests.js,windows-switch-tests.js"
$taskArgs += "$PSScriptRoot\LocalStorage.cs"
$taskArgs += "$PSScriptRoot\WindowsStartup.cs", "$PSScriptRoot\DesktopLifetime.cs"
$taskArgs += @("$PSScriptRoot\EventProtocol.cs","$PSScriptRoot\BootCoordinator.cs","$PSScriptRoot\FirmwareReadCoordinator.cs","$PSScriptRoot\LcdClockData.cs","$PSScriptRoot\LcdClockCoordinator.cs","$PSScriptRoot\NumPresenceCoordinator.cs","$PSScriptRoot\PeerStateData.cs")
$taskArgs += @("$PSScriptRoot\FirmwareImage.cs","$PSScriptRoot\KdRomProtocol.cs","$PSScriptRoot\KdFirmwarePlan.cs","$PSScriptRoot\KdRomTransaction.cs","$PSScriptRoot\KdRomWorker.cs","$PSScriptRoot\KdBootBinding.cs","$PSScriptRoot\KdFirmwareDiscovery.cs","$PSScriptRoot\HidHandleOwner.cs","$PSScriptRoot\KdFirmwareRecovery.cs","$PSScriptRoot\MainWindow.Firmware.cs","$PSScriptRoot\MainWindow.FullClean.cs","$PSScriptRoot\KdFirmwareWorkflow.cs","$PSScriptRoot\KdAssetClearCoordinator.cs","$PSScriptRoot\AppVersionCoordinator.cs")
$taskArgs += "$PSScriptRoot\NumFirmware.cs", "$PSScriptRoot\MainWindow.NumFirmware.cs"
$taskArgs += "$PSScriptRoot\NumModel.cs", "$PSScriptRoot\NumGmsNative.cs", "$PSScriptRoot\MainWindow.NumModel.cs", "$PSScriptRoot\GmsNativeBuildHash.cs"
$taskArgs += "$PSScriptRoot\NumOriginalBoot.cs", "$PSScriptRoot\NumIspFeatureTransport.cs"
$taskArgs += "$PSScriptRoot\NumFirmwarePreservation.cs"
$taskArgs += "$PSScriptRoot\NumRgbWire.cs", "$PSScriptRoot\NumLayersWire.cs", "$PSScriptRoot\MainWindow.NumRgb.cs"
$taskArgs += "$PSScriptRoot\NumLightingWire.cs", "$PSScriptRoot\MainWindow.NumWindows.cs", "$PSScriptRoot\MainWindow.NumBrightnessSync.cs"
$taskArgs += "$PSScriptRoot\MainWindow.LinkedWindows.cs"
$taskArgs += "$PSScriptRoot\NumInputWire.cs", "$PSScriptRoot\MainWindow.NumInput.cs"
$taskArgs += "$PSScriptRoot\KdKeyRemap.cs", "$PSScriptRoot\MainWindow.KdKeyRemap.cs"
$taskArgs += "$PSScriptRoot\Macro20Library.cs", "$PSScriptRoot\Macro20Client.cs", "$PSScriptRoot\Macro20Bridge.cs", "$PSScriptRoot\MainWindow.NumMacroRelay.cs", "$PSScriptRoot\NumMacroWire.cs"
$taskArgs += "$PSScriptRoot\CalculatorProtocol.cs", "$PSScriptRoot\MainWindow.NumCalculator.cs", "$PSScriptRoot\NumCalculatorCommands.cs"
$taskArgs += "$PSScriptRoot\MainWindow.Game.cs", "$PSScriptRoot\GameLibrary.cs"
$taskArgs += "$PSScriptRoot\NumSignalWire.cs"
$taskArgs += "$PSScriptRoot\DeviceCapabilities.cs", "$PSScriptRoot\RgbReadback.cs", "$PSScriptRoot\FnBindings.cs", "$PSScriptRoot\KdKeyMap.cs", "$PSScriptRoot\KdKeyMap.Data.cs"
$taskArgs += "$PSScriptRoot\KeyIndicatorState.cs"
$taskArgs += @("$PSScriptRoot\HidDiscoveryState.cs","$PSScriptRoot\WindowsHidDiscovery.cs","$PSScriptRoot\MainWindow.Service.cs","$PSScriptRoot\MainWindow.Fn.cs","$PSScriptRoot\FnUiBridge.cs")
$taskArgs += @("$PSScriptRoot\HidServiceContract.cs","$PSScriptRoot\MacroObject.cs","$PSScriptRoot\MacroTransfer.cs","$PSScriptRoot\MacroCoordinator.cs","$PSScriptRoot\HidFeatureExchange.cs","$PSScriptRoot\WindowsHidFeatureEndpoint.cs","$PSScriptRoot\WindowsHidTransport.cs")
$taskArgs += "$PSScriptRoot\WindowsHidStockFn.cs"
$taskArgs += @("$PSScriptRoot\GpuPreviewChecks.cs","/resource:$PSScriptRoot\gpu-preview-tests.js,gpu-preview-tests.js")
$taskArgs += @("$PSScriptRoot\AppProfile.cs","/resource:$PSScriptRoot\gpu-all-tests.js,gpu-all-tests.js")
$taskArgs += "/resource:$PSScriptRoot\profile-render-tests.js,profile-render-tests.js"
$taskArgs += "/resource:$PSScriptRoot\all-colors-tests.js,all-colors-tests.js"
$taskArgs += "/resource:$PSScriptRoot\interactive-colors-tests.js,interactive-colors-tests.js"
$taskArgs += "/resource:$PSScriptRoot\interactive-layers-tests.js,interactive-layers-tests.js"
$taskArgs += @("$PSScriptRoot\LayerChecks.cs","/resource:$PSScriptRoot\layer-tests.js,layer-tests.js")
$taskArgs += @("$PSScriptRoot\StarChecks.cs","/resource:$PSScriptRoot\stars-tests.js,stars-tests.js")

foreach($taskArg in $taskArgs){
    if($taskArg.StartsWith('/resource:')){$taskPath=$taskArg.Substring(10).Split(',')[0]}
    elseif($taskArg.StartsWith('/reference:')){$taskPath=$taskArg.Substring(11);if(-not [IO.Path]::IsPathRooted($taskPath)){continue}}
    elseif($taskArg.EndsWith('.cs')){$taskPath=$taskArg}
    else{continue}
    if(-not (Test-Path -LiteralPath $taskPath -PathType Leaf)){throw ('Missing build input: '+$taskPath)}
}
foreach($taskFile in $taskStoreResources){
    if(-not (Test-Path -LiteralPath (Join-Path $taskStore $taskFile) -PathType Leaf)){throw ('Missing Store resource: '+$taskFile)}
}
foreach($taskFile in $taskStoreFonts){
    if(-not (Test-Path -LiteralPath (Join-Path "$taskStore\fonts" $taskFile) -PathType Leaf)){throw ('Missing Store font: '+$taskFile)}
}
if(-not (Test-Path -LiteralPath $taskLcdCatalog -PathType Container)){throw 'Missing LCD system resource catalog'}
if(@(Get-ChildItem -LiteralPath $taskLcdCatalog -Filter '*.bin' -File).Count -eq 0){throw 'Empty LCD system resource catalog'}
$taskGmsAsset=Join-Path $taskRoot 'assets\native\MEDVED_GMS_NATIVE_019.exe'
if(!(Test-Path -LiteralPath $taskGmsAsset -PathType Leaf)){throw 'Build the GMS native helper before the application'}
$taskGmsPin=[regex]::Match([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'GmsNativeBuildHash.cs')),'Sha256\s*=\s*"([0-9a-f]{64})"')
if(!$taskGmsPin.Success -or (Get-FileHash -LiteralPath $taskGmsAsset -Algorithm SHA256).Hash.ToLowerInvariant() -ne $taskGmsPin.Groups[1].Value){throw 'GMS native helper build pin mismatch'}
if($PrepareOnly){'Current UI/resources/compiler inputs checked; no EXE built or application launched.';return}
if($ServerUpdate){
    $taskCompilerTemp=Join-Path $taskRoot 'build\CompilerTemp'
    New-Item -ItemType Directory -Path $taskRelease -Force | Out-Null
}else{
    $taskCompilerTemp=Join-Path $taskRelease 'Data'
    foreach($taskFirmwareFolder in @('KD87A\GAM','KD87A\GMS','NumPad\GAM','NumPad\GMS')){
        New-Item -ItemType Directory -Path (Join-Path (Join-Path $taskRelease 'FIRMWARE') $taskFirmwareFolder) -Force | Out-Null
    }
}
New-Item -ItemType Directory -Path $taskCompilerTemp -Force | Out-Null
$taskPreviousTemp=$env:TEMP;$taskPreviousTmp=$env:TMP
try{
$env:TEMP=$taskCompilerTemp;$env:TMP=$env:TEMP
if(!$ServerUpdate){
    New-Item -ItemType Directory -Path (Join-Path $taskRelease 'Themes') -Force | Out-Null
    $taskStoreRelease=Join-Path $taskRelease 'Resources\Store'
    $taskFontRelease=Join-Path $taskStoreRelease 'Fonts'
    New-Item -ItemType Directory -Path $taskFontRelease -Force | Out-Null
    foreach($taskFile in $taskStoreResources){Copy-Item -LiteralPath (Join-Path $taskStore $taskFile) -Destination $taskStoreRelease}
    foreach($taskFile in $taskStoreFonts){Copy-Item -LiteralPath (Join-Path "$taskStore\fonts" $taskFile) -Destination $taskFontRelease}
}
$taskLcdRelease=Join-Path $taskRelease 'Resources\LcdSystemResources'
New-Item -ItemType Directory -Path $taskLcdRelease -Force | Out-Null
Get-ChildItem -LiteralPath $taskLcdCatalog -File | ForEach-Object {Copy-Item -LiteralPath $_.FullName -Destination $taskLcdRelease}
Copy-Item -LiteralPath (Join-Path $taskDeps 'LICENSE.txt') -Destination (Join-Path $taskRelease 'WEBVIEW2_LICENSE.txt')
$taskNativeRelease=Join-Path $taskRelease 'Resources\Native'
New-Item -ItemType Directory -Path $taskNativeRelease -Force | Out-Null
$taskGmsNative=Join-Path $taskRoot 'assets\native\MEDVED_GMS_NATIVE_019.exe'
if(!(Test-Path -LiteralPath $taskGmsNative -PathType Leaf)){throw 'GMS native session module is missing'}
Copy-Item -LiteralPath $taskGmsNative -Destination $taskNativeRelease

$taskBuild=Join-Path $taskRoot 'build'
New-Item -ItemType Directory -Path $taskBuild -Force | Out-Null
$taskReleasePins=Join-Path $taskBuild 'ReleaseAssets.json'
$taskManifestTool=Join-Path $PSScriptRoot 'generate_update_manifest.py'
$taskPython=$Python
$taskManifestArgs=@()
if($ServerUpdate){
    $taskReleasePins=Join-Path $taskBuild 'ServerReleaseAssets.json'
    $taskManifestArgs+= '--server-update'
}
& $taskPython $taskManifestTool --resource-list $taskReleasePins @taskManifestArgs
if($LASTEXITCODE -ne 0){throw 'Release resource list generation failed'}
$taskArgs += "/resource:$taskReleasePins,ReleaseAssets.json"
& $taskCompiler @taskArgs
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed' }

if($ServerUpdate){
    & $taskPython $taskManifestTool --server-update
    if($LASTEXITCODE -ne 0){throw 'Update manifest generation failed'}
}
# Compilation only. Tests and application execution require a separate explicit
# user instruction; they are not part of building this candidate.
Get-FileHash -LiteralPath (Join-Path $taskRelease $taskExeName) -Algorithm SHA256 | Format-List

}finally{$env:TEMP=$taskPreviousTemp;$env:TMP=$taskPreviousTmp}
