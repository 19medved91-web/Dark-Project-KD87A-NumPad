$ErrorActionPreference = 'Stop'
$package = $PSScriptRoot
$project = Split-Path (Split-Path $package -Parent) -Parent
$go = 'C:\Program Files\Go\bin\go.exe'
$outputDirectory = Join-Path $project 'assets\native'
$output = Join-Path $outputDirectory 'MEDVED_NUM_BOOT_019.exe'
$work = Join-Path $project 'Data\Build\NUM_BOOT_019'
$evidence = Join-Path $project 'evidence\ORIGINAL_BOOT_019_0.3.117\NATIVE_BOOT_019'
if (-not (Test-Path -LiteralPath $go -PathType Leaf)) { throw 'Local Go compiler is missing.' }
if (Test-Path -LiteralPath $output) { throw 'Native BOOT output already exists; do not silently rebuild this functional version.' }
$settings = @{
    TEMP = (Join-Path $work 'tmp'); TMP = (Join-Path $work 'tmp')
    GOCACHE = (Join-Path $work 'gocache'); GOPATH = (Join-Path $work 'gopath')
    GOMODCACHE = (Join-Path $work 'gomodcache'); GOENV = 'off'; GOTELEMETRY = 'off'
    GOTOOLCHAIN = 'local'; GOPROXY = 'off'; GOSUMDB = 'off'; CGO_ENABLED = '0'
    GOOS = 'windows'; GOARCH = 'amd64'
}
$before = @{}
$oldLocation = Get-Location
try {
    foreach ($name in $settings.Keys) {
        $before[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
    }
    foreach ($directory in @($outputDirectory, $evidence, $settings.TEMP, $settings.GOCACHE, $settings.GOPATH, $settings.GOMODCACHE)) {
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
    }
    Set-Location -LiteralPath $package
    $arguments = @('build', '-trimpath', '-buildvcs=false', '-ldflags', '-s -w', '-o', $output, '.')
    $compilerOutput = & $go @arguments 2>&1
    $exitCode = $LASTEXITCODE
    $compilerOutput | Set-Content -LiteralPath (Join-Path $evidence 'GO_COMPILE_OUTPUT.txt') -Encoding UTF8
    if ($exitCode -ne 0) { throw "Production Go compiler failed with exit code $exitCode." }
    $file = Get-Item -LiteralPath $output
    [ordered]@{
        schema = 1; compiler = $go; command = $arguments; exitCode = $exitCode
        output = $output; bytes = $file.Length
        sha256 = (Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash.ToLowerInvariant()
        consoleSubsystem = $true; binaryExecuted = $false; testsExecuted = $false
        cgo = 0; os = 'windows'; arch = 'amd64'; dataRoot = $work
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $evidence 'PRODUCTION_BUILD.json') -Encoding UTF8
    Get-FileHash -LiteralPath $output -Algorithm SHA256
} finally {
    Set-Location -LiteralPath $oldLocation.Path
    foreach ($name in $before.Keys) {
        [Environment]::SetEnvironmentVariable($name, $before[$name], 'Process')
    }
}
