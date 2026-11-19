param(
    [Parameter(Mandatory)][string]$ControlExecutable,
    [Parameter(Mandatory)][string]$UpdatedExecutable,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [int]$Samples = 40
)
$ErrorActionPreference = 'Stop'
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw "Choose a new output directory: $output" }
New-Item -ItemType Directory -Path $output | Out-Null
$builds = @{}
foreach ($variant in @('control', 'updated')) {
    $exe = [IO.Path]::GetFullPath($(if ($variant -eq 'control') { $ControlExecutable } else { $UpdatedExecutable }))
    $directory = Split-Path $exe
    if (-not (Test-Path -LiteralPath (Join-Path $directory 'appdata/.input-latency-owned'))) {
        throw "Not an isolated benchmark build: $exe"
    }
    $builds[$variant] = @{ executable = $exe; assemblies = @{} }
    foreach ($assembly in @('Azunote.dll', 'Azunyan.WinUI.dll', 'Azunyan.Core.dll')) {
        $builds[$variant].assemblies[$assembly] = (Get-FileHash -LiteralPath (Join-Path $directory $assembly) -Algorithm SHA256).Hash
    }
}
$builds | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $output 'builds.json')
# Reversed editor order on the second process run. Do not build or run other UI
# tests while this foreground pixel workload is active.
$cases = @(
    @('final1-control-10k', 'control', 10000),
    @('final1-updated-10k', 'updated', 10000),
    @('final1-updated-1m', 'updated', 1000000),
    @('final1-control-1m', 'control', 1000000),
    @('final2-updated-10k', 'updated', 10000),
    @('final2-control-10k', 'control', 10000),
    @('final2-control-1m', 'control', 1000000),
    @('final2-updated-1m', 'updated', 1000000)
)
foreach ($case in $cases) {
    & "$PSScriptRoot/bin/Release/net10.0-windows/Azunote.InputLatency.exe" master $builds[$case[1]].executable $case[2] (Join-Path $output $case[0]) $Samples
    if ($LASTEXITCODE -ne 0) { throw "Measurement failed: $($case[0])" }
}
Write-Output "Completed notification comparison: $output"
