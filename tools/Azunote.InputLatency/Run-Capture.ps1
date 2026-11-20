param(
    [Parameter(Mandatory)][string]$NativeExecutable,
    [Parameter(Mandatory)][string]$MonacoExecutable,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [int]$Samples = 40
)
$ErrorActionPreference = 'Stop'
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw "Choose a new output directory: $output" }
New-Item -ItemType Directory -Path $output | Out-Null
$builds = @{}
foreach ($variant in @('native', 'monaco')) {
    $exe = [IO.Path]::GetFullPath($(if ($variant -eq 'native') { $NativeExecutable } else { $MonacoExecutable }))
    $directory = Split-Path $exe
    if (-not (Test-Path -LiteralPath (Join-Path $directory 'appdata/.input-latency-owned'))) { throw "Not an isolated build: $exe" }
    $builds[$variant] = @{ executable = $exe; assemblies = @{} }
    foreach ($assembly in @('Azunote.dll', 'Azunyan.WinUI.dll', 'Azunyan.Core.dll')) {
        $builds[$variant].assemblies[$assembly] = (Get-FileHash -LiteralPath (Join-Path $directory $assembly) -Algorithm SHA256).Hash
    }
}
$builds.observer = @{ assemblySha256 = (Get-FileHash -LiteralPath "$PSScriptRoot/bin/Release/net10.0-windows/Azunote.InputLatency.dll" -Algorithm SHA256).Hash }
$builds | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $output 'builds.json')
# Same binaries, reversed observer/editor order in round two. Foreground workload.
$cases = @(
    @('native', 'gdi'), @('native', 'dxgi'), @('monaco', 'dxgi'), @('monaco', 'gdi'),
    @('monaco', 'gdi'), @('monaco', 'dxgi'), @('native', 'dxgi'), @('native', 'gdi')
)
for ($i = 0; $i -lt $cases.Count; $i++) {
    $variant, $backend = $cases[$i]
    $name = "round$([int][Math]::Floor($i / 4) + 1)-$variant-$backend"
    & "$PSScriptRoot/bin/Release/net10.0-windows/Azunote.InputLatency.exe" $variant $builds[$variant].executable 1000000 (Join-Path $output $name) $Samples all $backend
    if ($LASTEXITCODE -ne 0) { throw "Measurement failed: $name" }
}
