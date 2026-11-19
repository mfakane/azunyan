param(
    [Parameter(Mandatory)][string]$CoreAssembly,
    [Parameter(Mandatory)][string]$PreparedDirectory
)
$ErrorActionPreference = 'Stop'
[void][Reflection.Assembly]::LoadFrom([IO.Path]::GetFullPath($CoreAssembly))
$root = [IO.Path]::GetFullPath($PreparedDirectory)
$rows = @()
foreach ($case in @('final1-master-10k', 'final1-master-1m')) {
    $text = [IO.File]::ReadAllText((Join-Path $root "$case/document.txt"))
    $document = [Azunyan.Core.Document]::new($text)
    $snapshot = $document.Snapshot
    for ($warmup = 0; $warmup -lt 10; $warmup++) {
        [void][Azunyan.Core.TextEditorCommands]::GetDocumentIndentationSettings($snapshot, $null, 4, [Azunyan.Core.IndentationInputMode]::Auto)
    }
    for ($sample = 0; $sample -lt 40; $sample++) {
        $started = [Diagnostics.Stopwatch]::GetTimestamp()
        [void][Azunyan.Core.TextEditorCommands]::GetDocumentIndentationSettings($snapshot, $null, 4, [Azunyan.Core.IndentationInputMode]::Auto)
        $elapsed = [Diagnostics.Stopwatch]::GetElapsedTime($started).TotalMilliseconds
        $rows += [pscustomobject]@{ characters = $text.Length; lines = $snapshot.Lines.LineCount; sample = $sample; milliseconds = $elapsed }
    }
    $document.CloseView()
}
$rows | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'indentation-component.json')
$rows | Group-Object characters | ForEach-Object {
    $times = @($_.Group.milliseconds | Sort-Object)
    '{0} characters: p50={1:N3}ms, p95={2:N3}ms' -f $_.Name,$times[19],$times[37]
}
