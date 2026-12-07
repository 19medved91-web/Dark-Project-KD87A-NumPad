#requires -Version 5.1
[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$ReleaseDir)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop') {
    throw 'Run this script with Windows PowerShell 5.1 (powershell.exe).'
}

$release = (Get-Item -LiteralPath $ReleaseDir).FullName
$manifestPath = Join-Path $release 'update.json'
$manifestHash = 'b71ad0f1786b69a356fb94a05c991443c1689d0656151676293ec9ef2be56ca2'
$exeHash = '191a5c834f5a26d0eaac0d6b9e7a85c6fa60f265bcbe19196cf931c238c9cee7'
$exeName = 'MEDVED_CONTROL_CENTER_1.3.10.exe'
$inputs = [ordered]@{}

function Get-BytesHash([byte[]]$Bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace('-', '') }
    finally { $sha.Dispose() }
}

$manifestBytes = [IO.File]::ReadAllBytes($manifestPath)
if ((Get-BytesHash $manifestBytes) -ne $manifestHash) {
    throw 'The update.json file does not match release 1.3.10.'
}
$manifest = [Text.Encoding]::UTF8.GetString($manifestBytes) | ConvertFrom-Json
$exePath = Join-Path $release $exeName
# Keep the file stable between verification and reflection-only loading.
$exeLock = [IO.File]::OpenRead($exePath)
try {
    foreach ($entry in $manifest.files) {
        $relative = $entry.path
        $path = Join-Path $release $relative
        if ($relative -eq $exeName) {
            if ($exeLock.Length -ne $entry.bytes -or (Get-FileHash -InputStream $exeLock -Algorithm SHA256).Hash -ne $exeHash) {
                throw "Release executable does not match $exeName."
            }
            continue
        }
        $bytes = [IO.File]::ReadAllBytes($path)
        if ($bytes.Length -ne $entry.bytes -or (Get-BytesHash $bytes) -ne $entry.sha256) {
            throw "Release file does not match update.json: $relative"
        }
        if ($relative -eq 'WEBVIEW2_LICENSE.txt') {
            $inputs['deps/webview2/LICENSE.txt'] = $bytes
        } elseif ($relative.StartsWith('Resources/LcdSystemResources/')) {
            $inputs[$relative.Replace('Resources/LcdSystemResources/', 'assets/LcdSystemResources/')] = $bytes
        } elseif ($relative -eq 'Resources/Native/MEDVED_GMS_NATIVE_019.exe') {
            $inputs['assets/native/MEDVED_GMS_NATIVE_019.exe'] = $bytes
        }
    }

    $embedded = [ordered]@{
        'medved-logo.png' = 'assets/medved-logo.png'
        'medved-emblem.png' = 'assets/medved-emblem.png'
        'medved.ico' = 'assets/medved.ico'
        'kd-clean.md' = 'assets/kd-clean.md'
        'kd-clean-gms.md' = 'assets/kd-clean-gms.md'
        'EmbeddedStore/bear-kd.md.theme' = 'assets/store/bear-kd.md.theme'
        'Microsoft.Web.WebView2.Core.dll' = 'deps/webview2/lib/net462/Microsoft.Web.WebView2.Core.dll'
        'Microsoft.Web.WebView2.WinForms.dll' = 'deps/webview2/lib/net462/Microsoft.Web.WebView2.WinForms.dll'
        'WebView2Loader.dll' = 'deps/webview2/runtimes/win-x64/native/WebView2Loader.dll'
    }
    for ($index = 0; $index -le 20; $index++) {
        $extension = if ($index -le 12) { 'otf' } else { 'ttf' }
        $font = 'clock-font-{0:00}.{1}' -f $index, $extension
        $embedded["EmbeddedStore/Fonts/$font"] = "assets/store/fonts/$font"
    }
    $assembly = [Reflection.Assembly]::ReflectionOnlyLoadFrom($exePath)
    foreach ($resource in $embedded.Keys) {
        $stream = $assembly.GetManifestResourceStream($resource)
        if ($null -eq $stream) { throw "Missing embedded resource: $resource" }
        $memory = New-Object IO.MemoryStream
        try {
            $stream.CopyTo($memory)
            $inputs[$embedded[$resource]] = $memory.ToArray()
        } finally { $memory.Dispose(); $stream.Dispose() }
    }
} finally { $exeLock.Dispose() }

# Check every existing input before adding any. A retry can reuse identical files.
foreach ($key in $inputs.Keys) {
    $dest = Join-Path $PSScriptRoot $key
    if ([IO.File]::Exists($dest) -and (Get-FileHash -LiteralPath $dest -Algorithm SHA256).Hash -ne (Get-BytesHash $inputs[$key])) {
        throw "Existing build input differs from release 1.3.10: $dest"
    }
}
foreach ($key in $inputs.Keys) {
    $dest = Join-Path $PSScriptRoot $key
    if ([IO.File]::Exists($dest)) { continue }
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
    $temp = $dest + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::WriteAllBytes($temp, $inputs[$key])
        [IO.File]::Move($temp, $dest)
    } finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }
}
"Prepared $($inputs.Count) build inputs from MEDVED Control Center 1.3.10."
