param(
    [string]$MasterRef = 'master',
    [string]$MonacoRef = 'HEAD',
    [string]$OutputDirectory = "artifacts/editor-latency-$(Get-Date -Format yyyyMMdd-HHmmss)"
)
$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
Push-Location $repository
try {
    $output = [IO.Path]::GetFullPath($OutputDirectory)
    if (Test-Path -LiteralPath $output) { throw "Choose a new output directory: $output" }
    New-Item -ItemType Directory -Path $output | Out-Null
    $revisions = @{}
    foreach ($variant in @('master', 'monaco')) {
        $reference = if ($variant -eq 'master') { $MasterRef } else { $MonacoRef }
        $revisions[$variant] = (git rev-parse $reference).Trim()
        if ($LASTEXITCODE -ne 0) { throw "Could not resolve $reference" }
        $archive = Join-Path $output "$variant.zip"
        git archive $reference --format=zip "--output=$archive"
        if ($LASTEXITCODE -ne 0) { throw "Could not archive $reference" }
        $source = Join-Path $output "$variant-source"
        Expand-Archive -LiteralPath $archive -DestinationPath $source
        $localPackages = Join-Path $repository 'artifacts/packages'
        if (Test-Path -LiteralPath $localPackages) {
            $packageDestination = Join-Path $source 'artifacts/packages'
            New-Item -ItemType Directory -Path $packageDestination -Force | Out-Null
            Get-ChildItem -LiteralPath $localPackages -Filter '*.nupkg' -File | Copy-Item -Destination $packageDestination
        }
        # Isolate the benchmark from installed/development instances. No editor code changes.
        $identity = Join-Path $source 'src/Azunote.Ipc/ApplicationIdentity.cs'
        $identityText = [IO.File]::ReadAllText($identity).Replace('Azunote.Dev', "Azunote.Benchmark.$variant")
        [IO.File]::WriteAllText($identity, $identityText)
        Push-Location $source
        try {
            dotnet build src/Azunote/Azunote.csproj -c Release -p:PublishAot=false -p:PublishTrimmed=false --nologo > build.log 2>&1
            if ($LASTEXITCODE -ne 0) { throw "Build failed; see $source/build.log" }
        } finally { Pop-Location }
        $appdata = Join-Path $source 'src/Azunote/bin/Release/net10.0-windows10.0.19041.0/win-x64/appdata'
        New-Item -ItemType Directory -Path $appdata -Force | Out-Null
        New-Item -ItemType File -Path (Join-Path $appdata '.input-latency-owned') | Out-Null
        [IO.File]::WriteAllText((Join-Path $appdata 'settings.toml'), @'
fontFamily = "Consolas"
fontSize = 14
windowSnapping = false
[tools]
powerShellWarmIdleProcesses = 0
'@)
    }
    $revisions | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'revisions.json')
    Write-Output "Prepared benchmark builds: $output"
} finally { Pop-Location }
