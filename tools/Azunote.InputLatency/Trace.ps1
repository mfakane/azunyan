param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [int]$Characters = 10000,
    [int]$Samples = 20,
    [ValidateSet('gdi', 'dxgi')][string]$CaptureBackend = 'gdi'
)
$ErrorActionPreference = 'Stop'
# Enable [debug] logging = ["key", "input", "render"] in the isolated build first.
# The shared log's wall-clock headers are written asynchronously; analyze the
# embedded Stopwatch ticks and elapsed fields instead.
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw "Choose a new output directory: $output" }
$log = Join-Path $env:TEMP "Azunote/logs/azunote-$(Get-Date -Format yyyyMMdd).log"
$before = if (Test-Path -LiteralPath $log) { [IO.File]::ReadAllText($log).Length } else { 0 }
& "$PSScriptRoot/bin/Release/net10.0-windows/Azunote.InputLatency.exe" master $Executable $Characters $output $Samples all $CaptureBackend
if ($LASTEXITCODE -ne 0) { throw "Trace workload failed: $output" }
Start-Sleep -Seconds 1
$slice = [IO.File]::ReadAllText($log).Substring($before)
if ($slice -notmatch 'input-document-applied') { throw 'No input trace. Check debug.logging and the instrumented build.' }
[IO.File]::WriteAllText((Join-Path $output 'trace.log'), $slice)
node "$PSScriptRoot/trace-summary.mjs" (Join-Path $output 'trace.log') (Join-Path $output 'metadata.json') (Join-Path $output 'trace-summary.json')
if ($LASTEXITCODE -ne 0) { throw 'Could not summarize trace.' }
