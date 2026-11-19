param(
    [Parameter(Mandatory)][string]$PreparedDirectory,
    [int]$Samples = 40
)
$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$prepared = [IO.Path]::GetFullPath($PreparedDirectory)
Push-Location $repository
try {
    dotnet build tools/Azunote.InputLatency/Azunote.InputLatency.csproj -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Harness build failed.' }
    $cases = @(
        @('master',10000,'final1-master-10k'), @('monaco',10000,'final1-monaco-10k'),
        @('monaco',1000000,'final1-monaco-1m'), @('master',1000000,'final1-master-1m'),
        @('monaco',10000,'final2-monaco-10k'), @('master',10000,'final2-master-10k'),
        @('master',1000000,'final2-master-1m'), @('monaco',1000000,'final2-monaco-1m')
    )
    foreach ($case in $cases) {
        $variant = $case[0]
        $name = $case[2]
        $destination = Join-Path $prepared $name
        if (Test-Path -LiteralPath $destination) { throw "A measurement already exists: $destination" }
        $executable = Join-Path $prepared "$variant-source/src/Azunote/bin/Release/net10.0-windows10.0.19041.0/win-x64/Azunote.exe"
        & tools/Azunote.InputLatency/bin/Release/net10.0-windows/Azunote.InputLatency.exe $variant $executable $case[1] $destination $Samples > "$destination.log" 2>&1
        if ($LASTEXITCODE -ne 0) { throw "Measurement failed; see $destination.log" }
        Get-Content -LiteralPath "$destination.log" -Tail 5
    }
    node tools/Azunote.InputLatency/summarize.mjs $prepared
    if ($LASTEXITCODE -ne 0) { throw 'Summary failed.' }
} finally { Pop-Location }
