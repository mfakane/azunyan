# Input-to-screen comparison

Recorded results: [2026-11-20 comparison](RESULTS-2026-11-20.md).
Follow-up: [native stage tracing](NATIVE-TRACE-2026-11-20.md) and
[first native optimizations](OPTIMIZATION-2026-11-20.md), followed by
[earlier input notification and status reuse](NOTIFICATION-2026-11-20.md).
Next: [empty provider updates and deletion pairs](UPDATES-2026-11-20.md).
Current native rendering: [direct text presentation](PRESENTATION-2026-11-20.md).
Fresh comparison: [optimized native versus current Monaco](HEAD-TO-HEAD-2026-11-20.md).
Completion follow-up: [virtualized labels and snapshot word indexing](COMPLETION-2026-11-20.md).
Popup follow-up: [position-only provider presentation](POPUP-2026-11-20.md).
Capture diagnostics: [GDI and desktop duplication](CAPTURE-2026-11-20.md).
Completion startup: [offscreen realization buffer](REALIZATION-2026-11-20.md).

Windows-only, foreground desktop benchmark comparing the actual Azunote binaries.
It sends Windows `SendInput` keyboard events to each editor and observes rendered
glyphs or completion text in desktop pixels. It does not compare an internal
native draw callback to a browser animation callback.

## Reproduce

Requires Windows with an unlocked interactive desktop, .NET 10, Node.js, and the
normal Azunote build prerequisites (including the pinned Win2D package). These
commands archive the two commits into a new directory, build Release managed
x64 applications with the same SDK, and run the comparison:

```powershell
pwsh tools/Azunote.InputLatency/Prepare.ps1 -MasterRef master -MonacoRef aa93f54 -OutputDirectory artifacts/editor-comparison
pwsh tools/Azunote.InputLatency/Run.ps1 -PreparedDirectory artifacts/editor-comparison
```

To compare a newer native component against Monaco while retaining the native
shell, add `-NativeEditorRef <commit>` to preparation. This replaces the complete
Core/WinUI source trees and status presenter from that commit, and aligns the
native application's Windows App SDK with the component's version. Source
replacement is confined to the newly extracted native archive. The summary labels that column with the component
revision, and records both the shell and component revisions plus build hashes.

The runner temporarily brings each test window forward and sends real keyboard
input. Do not cover it or use the keyboard while measuring. If it loses the
foreground, the sender stops and the case fails instead of sending more keys
to another application. Existing application instances and documents are not
closed. Only the benchmark process and its child processes are terminated.

Archived builds change only the development instance name to
`Azunote.Benchmark.master` / `Azunote.Benchmark.monaco`, keeping them separate
from ordinary Azunote. Each has its own portable `appdata`. A marker is required
before the harness will launch it; backups in that marked directory are removed
between cases. Never add this marker to a normal application directory.

## Workload and endpoints

- Plain text, approximately 10,000 and 1,000,000 characters, identical CRLF data,
  Consolas 14, no wrapping, 96 DPI on the recorded machine. Native and Monaco
  retain their normal line heights and their own completion implementations.
- First line has 32 spaces; candidate words are below 32 blank lines so neither
  glyph nor popup detection can mistake document text for the result.
- A 32-space span measures the actual glyph pitch. Calibration verifies that
  the empty cell has no text and the inserted `m` has dark pixels. Detection
  excludes the caret at the edge of the cell. Calibration screenshots are saved.
- Single `m`: timestamp immediately before `SendInput`, ending when the glyph is
  visible. Five warm-ups precede 40 measured samples per process.
- Backspace: timestamp before the key until the same glyph disappears. These
  follow insertion immediately, so they can expose pending work after local paint.
- Continuous input: 32 characters at target 20 and 100 keys/second, three bursts
  per process. A separate sender runs independently of capture. Every character
  has a sent and observed timestamp; actual send offsets are saved. The resulting
  text is checked for missing or duplicated characters outside the timed loop.
  Resetting uses paced backspaces and waits for a blank cell.
- Completion: `Ctrl+Space` after `ben` until candidate text is visible in the popup
  region. There are 40 warm requests per process. The separately recorded first
  explicit request is **not cold**: typing the prefix may already warm completion.
- Two process runs per editor/size with reversed editor order: 80 single-key,
  80 backspace, 192 continuous-input, and 80 warm-completion samples per group.
  The sender uses a 1ms timer period and records actual send times.

The pixel observer uses a persistent GDI DIB and `BitBlt`/`GdiFlush`, polling only
the relevant rectangle. Capture durations are saved to quantify its resolution.
On the recorded desktop the observer is approximately refresh-frame limited.
Reported latency is **SendInput to first desktop capture containing the result**,
an upper-bound observation with capture quantization; it is not a precise
physical-key-to-photon measurement. Sampling can add roughly a frame. Subframe
differences should not be interpreted as renderer speedups.

## Output and limits

Each case saves metadata, samples, capture times and calibration/completion
screenshots. Failed cases retain `samples.partial.json` and failure details but
are excluded from the complete summary. `summarize.mjs` writes combined raw CSV,
nearest-rank p50/p95/max, and a Markdown table. A timeout is a failed observation,
not proof of a lost key.

This tests ASCII keyboard delivery and default document-word completion in plain
text. It does not measure real IME composition, LSP/server completion, syntax-heavy
documents, Narrator, ARM64, Native AOT, startup, remote-display transport, physical
display response, or peak throughput. The Monaco prototype has incomplete feature
parity and a host synchronization bridge; its results describe this implementation,
not standalone Monaco or a fully equivalent replacement. Re-run on other machines
and refresh rates before treating the numbers as general.

## Deletion pairs

To distinguish deletion immediately after a visible insertion from deletion
after the editor settles, run the optional workload on an isolated build:

```powershell
./tools/Azunote.InputLatency/bin/Release/net10.0-windows/Azunote.InputLatency.exe master <exe> 1000000 artifacts/delete-pairs 40 delete-pairs
node tools/Azunote.InputLatency/summarize-delete-pairs.mjs artifacts/delete-summary native=artifacts/delete-pairs
```

Each of four conditions has three warm-ups followed by the requested sample
count: delete immediately after observing insertion, wait 100 or 500 ms after
observing it, or target 100 ms after sending insertion. The last condition still
waits until insertion is observed, so actual key gaps are recorded. Each pair
records deletion latency, insertion latency, total insertion-to-deletion time,
actual key gap, and observed hold. Totals include intentional waits and must be
compared within the same condition. The full document must match its initial
text after every condition. Use reversed process order for stronger comparisons;
one short process run is exploratory evidence.

`trace-summary.mjs` also counts render preparations and Canvas draws attributed
to the most recent input sequence. Provider callbacks can arrive after another
input, so these counts describe update load, not exact causal ownership. Native
Canvas invalidations may coalesce; fewer preparations need not mean fewer draws.
`Azunote.Shell` metrics include `status.refresh` and `status.indentation-infer`
for measuring shell updates with a listener such as `dotnet-counters`.

The two-build runner and `summarize-notification.mjs` can be reused for later
native changes. Supply `provenance.json` beside `builds.json`, with `controlCode`
and `updatedCode` strings, to identify the actual source of both builds.

## Frame and capture timing

The harness writes `capture-spans.json`, containing probe rectangles and each
capture's monotonic start/end ticks. Captures often block for about one refresh
frame; their ending timestamps must not be mistaken for the exact moment pixels
became visible. Existing sample endpoints remain unchanged.

With native render diagnostics enabled, `trace-summary.mjs` retains Canvas draws,
swap-chain Present calls, XAML Rendered callbacks and key events. Canvas records
include both the oldest and newest pending invalidation waits and the number of
coalesced invalidations. `Rendered` and a returned `Present` are **not** physical
display timestamps. Only diagnostic logging subscribes to `Rendered`; normal
operation does not add a continuous Rendering callback.

After `Trace.ps1` completes on a frame-instrumented native build:

```powershell
node tools/Azunote.InputLatency/frame-summary.mjs artifacts/frame-trace artifacts/frame-trace/frame-summary.json
```

The frame summary associates every burst character with its first containing
draw/submission, including characters coalesced into a later frame. It requires
exactly 32 key callbacks and 32 one-character append edits at offsets 32–63,
then checks the draw snapshot length and caret. Unmatched bursts are reported
and excluded from character stage summaries. This association applies to the
benchmark's ASCII workload, not general typing or IME composition. Character
samples sharing a draw are correlated. In the swap-chain path, `drawEndedTicks`
denotes the return from Present; the underlying Canvas draws remain separate.

## Native pipeline tracing

The editor's opt-in `key`, `input`, and `render` diagnostics include monotonic
`Stopwatch` ticks. New workload samples retain the same clock's `sentTicks` and
`observedTicks`, allowing cross-process correlation on Windows. Use a dedicated
native build containing the updated `AzunyanEditorView.xaml.cs` and
`AzunyanEditorView.Rendering.cs`; the Monaco branch's visible editor does not
exercise this native keyboard path. For example, copy those two files into a
fresh master archive prepared above and rebuild it with the same Release flags.
Do not modify the archived builds used for the recorded baseline.

Add to that isolated build's `appdata/settings.toml`:

```toml
[debug]
logging = ["key", "input", "render"]
```

```powershell
dotnet build tools/Azunote.InputLatency -c Release
pwsh tools/Azunote.InputLatency/Trace.ps1 -Executable <isolated-native-Azunote.exe> -OutputDirectory artifacts/native-trace-10k -Characters 10000
```

`Trace.ps1` retains the shared diagnostic log's newly appended slice. Use one
logging editor instance at a time, avoid crossing midnight, and ensure other
editor instances have detailed logging disabled. The slice is a local diagnostic
artifact; inspect it before sharing. The log's wall-clock headers are written by
a background writer, so they must not be used to measure event timing.

`trace-summary.mjs` pairs isolated insertion/deletion samples only when exactly
one matching native input operation occurs between send and observation. It keeps
the first Canvas draw per input and reports inputs without draws (frames can be
coalesced during bursts). `latestKey` is context, not an asserted one-to-one IME
correlation. Queued editor commands receive their own input IDs, with time from
key receipt to execution reported separately. Their `inputElapsedMs` starts at
command execution; native text input's starts at the editor's input notification
callback (the queued early flush or the platform TextChanged fallback).
`document-applied` precedes automation notification and provider/render work.

Detailed logging adds overhead. Canvas draw completion is not presentation, and
draw-to-capture includes compositor scheduling and the observer's quantization.
Use this trace to locate stages; validate speedups with logging disabled using
the common pixel endpoint.

## Desktop duplication observer

The harness accepts an optional final `gdi|dxgi` argument after the workload
(`all` or `delete-pairs`). GDI remains the default, preserving the historical
endpoint. DXGI uses one Desktop Duplication session and a cached GPU desktop
image, then reads back each small probe rectangle. It requires one unrotated
output containing every probe; unsupported output/format or capture loss fails
the run rather than switching backends. The tool alone depends on pinned
Vortice.Direct3D11 3.8.3; the editor has no added dependency.

`observedTicks` and `milliseconds` still describe completion of image detection.
DXGI samples additionally record `desktop.UpdatedTicks` and `AccumulatedFrames`.
The former is LastPresentTime from the first acquired image containing the
expected pixels, in QPC/Stopwatch ticks. It timestamps a desktop image update,
not photons or an application's Present. More than one accumulated frame means
intermediate updates were skipped. Cursor-only acquisitions do not replace the
cached desktop timestamp. Capture spans retain these companion timestamps too.
The full workload records companions for typing, Backspace, bursts and completion;
the older optional delete-pairs output retains its historical fields.

Compare the capture methods on identical isolated binaries, with logging off:

```powershell
pwsh tools/Azunote.InputLatency/Run-Capture.ps1 -NativeExecutable <native.exe> -MonacoExecutable <monaco.exe> -OutputDirectory artifacts/capture-comparison -Samples 40
node tools/Azunote.InputLatency/capture-summary.mjs artifacts/capture-comparison tools/Azunote.InputLatency/results/capture-comparison.json
```

This runs two reversed-order rounds of four cases at 1m characters, retaining
assembly hashes, metadata, raw samples, capture durations and screenshots.
The summary rejects missing/duplicate samples and desktop timestamps outside
the send/observation interval. Capture backends can themselves alter compositor
behavior and CPU/GPU load: differences between their results are a measurement
method comparison, not an editor optimization. Keep method-specific results
separate when comparing future editor changes.
