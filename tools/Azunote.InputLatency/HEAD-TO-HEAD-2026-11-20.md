# Current native editor versus the Monaco prototype, 2026-11-20

This is a fresh comparison of the optimized native component and the Monaco
prototype at `6032953`. Earlier measurements are not pooled into these results.
The benchmark sends real keyboard input to the actual applications and observes
glyphs or completion text in desktop pixels, using the same endpoint for both.

Isolated typing reached the same observed latency range as Monaco. Native
Backspace and 100 keys/s bursts had lower medians in both document sizes.
Monaco still displayed completion text substantially sooner. The results do
not establish one editor as faster for every operation.

## Sources and setup

- Native shell: master `938fc209b99de622809ecc192e8bb7a9ac53624a`, with the complete
  Core/WinUI component sources and status presenter from
  `60329531b1bb00b6b924d5fbdee2e37543fd3dd7`. This includes the early native input
  notification, ASCII boundary shortcuts, status caching, completion transition
  removal and direct text swap-chain presentation.
- Monaco application: `60329531b1bb00b6b924d5fbdee2e37543fd3dd7`, including its
  WebView2 host bridge and the same Core/WinUI component sources. It retains its
  normal Monaco rendering and completion implementations.
- Both rebuilt as managed x64 Release with `PublishAot=false` and
  `PublishTrimmed=false`. Windows App SDK is **2.6.5 in both applications**; the
  preparation script aligns the native shell's SDK with the requested component.
  Same pinned Win2D package, .NET 10.0.15 runtime and build SDK 10.0.404.
- Monaco 0.57.0; installed WebView2 runtime 157.0.4341.60. The harness records
  the browser user agent in each Monaco case. CDP is used for setup and text
  verification outside the timed input observation, without a JavaScript CPU
  profiler or debugger instrumentation.
- Same Windows build 26300 desktop, 96 DPI, approximately 59 Hz. Both windows
  are positioned/sized identically. Consolas 14, no wrapping, identical CRLF
  files of 10,058 and 1,000,082 characters. Default per-editor line heights
  remain 17 DIPs native and 19 DIPs Monaco. No language server.
- Fresh per-case processes, isolated portable appdata and WebView2 profiles,
  PowerShell idle pool disabled, diagnostic logging disabled. Existing user
  application instances are not closed or reused.

The raw case name/variant `master` denotes the **optimized native build** in
this comparison. `revisions.master` identifies its shell base; `nativeEditor`
identifies the component revision. It must not be read as unmodified master.
The summary records application/component assembly hashes and the Monaco bundle
hash so the measured builds can be identified independently of their labels.

## Workload and interpretation

Two processes per editor/document size, reversing editor order on the second
run. Each process has five insertion warm-ups, 40 measured isolated insertions
and immediate Backspaces, three 32-character bursts at 20 and 100 keys/s, and
40 warm explicit completion requests after `ben`. Continuous input has a sender
independent of capture; its actual send offsets are recorded. Burst text is
checked for missing/duplicated characters outside the timed loop.

Thus each editor/size has 80 samples per isolated operation/warm completion and
192 character samples from six correlated bursts per rate. Percentiles use
nearest rank. The separately saved first explicit completion is warmed by prefix
typing and has only two samples; it is not a cold-start benchmark.

The endpoint is **SendInput to the first desktop capture containing the result**,
not physical key-to-photon latency. Capture start/end timestamps and durations
are recorded; capture can block for approximately a refresh frame. Differences
smaller than that resolution should not establish renderer superiority.

## Results

All eight cases completed and every burst passed its missing/duplicate-character
check. No builds, profilers or other UI tests ran during the timed comparison;
normal desktop background applications remained running. Capture durations
across the cases had p50 15.86–16.25 ms and p95 17.44–17.93 ms.

Times are **p50 / p95 milliseconds**:

| Document | Operation | Optimized native | Current Monaco prototype |
| --- | --- | ---: | ---: |
| 10,058 | Single key | 18.6 / 24.9 | 19.5 / 27.5 |
| 10,058 | Backspace | 16.7 / 18.2 | 32.5 / 33.9 |
| 10,058 | Continuous 20 keys/s | 16.3 / 18.3 | 16.8 / 33.4 |
| 10,058 | Continuous 100 keys/s | 32.1 / 61.9 | 52.3 / 74.3 |
| 10,058 | Warm completion | 56.1 / 72.5 | 25.1 / 38.4 |
| 1,000,082 | Single key | 18.2 / 25.3 | 20.0 / 35.7 |
| 1,000,082 | Backspace | 16.8 / 32.3 | 33.2 / 34.3 |
| 1,000,082 | Continuous 20 keys/s | 15.9 / 18.4 | 17.0 / 34.1 |
| 1,000,082 | Continuous 100 keys/s | 26.2 / 51.5 | 98.5 / 162.4 |
| 1,000,082 | Warm completion | 65.2 / 77.6 | 39.4 / 50.0 |

The ~1–2 ms isolated-typing median differences are below the capture resolution;
they support similar observed responsiveness, rather than a precise ranking.
Normal-rate typing medians are also close, although Monaco's p95 was higher in
these runs. Backspace's native median was about half Monaco's, but the large
document's slower native samples reached a similar two-frame range.

At 100 keys/s, native's 1m-document median was 26.2 ms versus 98.5 ms for this
Monaco integration. Completion went the other way: native took 56–65 ms versus
25–39 ms. Further native optimization should therefore investigate candidate
computation and popup presentation separately; this benchmark does not identify
which of those accounts for the difference.

See [summary, metadata, capture durations and build hashes](results/2026-11-20-head-to-head.json)
and [raw pixel samples with sent/observed ticks](results/2026-11-20-head-to-head-samples.csv).

This compares the two Azunote implementations, including the Monaco prototype's
host synchronization and incomplete feature parity. It is not a comparison of
standalone Monaco against a standalone native layout engine. IME composition,
LSP completion, syntax-heavy documents, startup, peak throughput, GPU memory,
energy use, ARM64, AOT and other refresh rates are outside this workload.

## Reproduce

From an unlocked interactive Windows desktop with the normal build prerequisites:

```powershell
./tools/Azunote.InputLatency/Prepare.ps1 -MasterRef 938fc20 -NativeEditorRef 6032953 -MonacoRef 6032953 -OutputDirectory artifacts/head-to-head-new
./tools/Azunote.InputLatency/Run.ps1 -PreparedDirectory artifacts/head-to-head-new -Samples 40
```

Use a new output directory. The runner temporarily focuses test windows and
stops if focus is lost. It terminates only its own process trees. Do not build,
run other UI tests or use the keyboard during the measurement. The native
components are replaced only inside the newly extracted source archive; the
rest of that native shell remains at the stated base revision.

Detailed metadata, calibration/completion screenshots, capture spans, individual
case JSON and build logs remain under `artifacts/head-to-head-6032953/`.

Both fresh Release builds and the updated harness built successfully, with the
existing menu parameter analyzer warning in each app build. The summary checks
case count, editor/size metadata and per-operation sample counts before writing
results. No application implementation changed for this comparison; the native
component at `6032953` had already passed the UI and other checks recorded in
[the presentation report](PRESENTATION-2026-11-20.md).
