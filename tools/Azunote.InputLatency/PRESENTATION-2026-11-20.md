# Direct native text presentation, 2026-11-20

The native text renderer now presents its text through a `CanvasSwapChainPanel`.
The document model, text layout, native text input/IME, provider results and
completion popup retain their existing implementations. This targets the long
wait for XAML's Canvas Draw event during fast typing.

## Evidence for the change

The previous first-draw summary omitted characters that were coalesced into a
later frame. New draw records include snapshot length and caret position, so a
burst character can be associated with its first *containing* frame, rather than
requiring an individual Draw for its input ID. Association is accepted only
after checking all 32 key callbacks, all 32 one-character append edits and their
offsets, and each frame's snapshot length/caret. All six bursts in each baseline
run met those checks.

Two logging-enabled diagnostic processes, 15 isolated samples per operation and
three 32-character bursts at each rate, gave these median stage times in ms:

| Document | Operation | Send → native edit callback | Edit callback → containing Canvas Draw end | Total pixel endpoint |
| --- | --- | ---: | ---: | ---: |
| 10,058 | Single key | 5.4 | 3.4 | 39.7 |
| 10,058 | Continuous 20 keys/s | 5.6 | 1.6 | 32.4 |
| 10,058 | Continuous 100 keys/s | 11.4 | 110.1 | 149.2 |
| 1,000,082 | Single key | 6.4 | 2.2 | 38.3 |
| 1,000,082 | Continuous 20 keys/s | 6.5 | 1.8 | 33.3 |
| 1,000,082 | Continuous 100 keys/s | 14.1 | 121.7 | 162.3 |

Stage medians need not sum to the median total. At 100 keys/s, only 2–3 Canvas
Draw events occurred per 32-character burst. The oldest pending invalidation
waited as long as 351.8 ms. At 20 keys/s, all 32 characters received Draw events.
XAML Rendered callbacks were similarly sparse during the fast bursts; their
reported frame CPU durations were small when they did occur. This localizes a
large part of stress latency to waiting for the frame callback, rather than
glyph drawing CPU time or document updates.

This is consistent with the pinned Win2D implementation: CanvasControl
Invalidate registers a one-shot XAML CompositionTarget.Rendering handler, and
DrawControl runs inside that handler. See the
[pinned CanvasControl source](https://github.com/microsoft/Win2D/blob/25680382dd2136779e10ea6084f0c5ba437ae288/winrt/lib/xaml/CanvasControl.cpp).
The measurements do not establish the exact internal XAML scheduling policy
responsible for the gap.

Keeping an additional Rendering handler registered for 80 ms after each edit
was tried in one small-document diagnostic process. It still produced only
three draws per fast burst, with a 144.9 ms total median, and slowed normal
typing/Backspace in that run. That candidate was not adopted. The retained
renderer has no continuous Rendering handler or idle frame timer.

Baseline diagnostics:
[10k stages and per-character associations](results/2026-11-20-frames-before-10k.json),
[1m](results/2026-11-20-frames-before-1m.json),
[rejected frame-pulse diagnostic](results/2026-11-20-frames-pulse-10k.json).

## Rendering and resource lifetime

`ProjectedTextRenderer` creates a text swap-chain panel alongside the existing
CanvasControl after that control loads, below the existing overlay. Each
prepared viewport is drawn with the same row-drawing method and submitted with
`Present(0)`. Text updates can therefore reach the composition swap chain before
the underlying CanvasControl receives its next XAML Draw callback. Win2D
documents this independent update path in
[using Win2D without built-in controls](https://learn.microsoft.com/en-us/windows/apps/develop/win2d/using-win2d-without-built-in-controls).

CanvasControl remains the device/resource owner and continues its existing
underlying Draw path. This intentionally retains some duplicate drawing work;
it keeps the existing layout/resource lifecycle while changing presentation.
The swap chain uses the same device and is cleared with the editor background.
Lost-device submissions notify that device, and CreateResources discards the
old swap chain along with text layout resources. Requested DIP dimensions are
remembered to avoid repeatedly resizing pixel-rounded buffers on fractional
DPI. Actual viewport/DPI changes resize the buffers. Disposal detaches the
Loaded/diagnostic handlers, clears the panel's swap chain, disposes it and
removes the owned panel.

The gutter, caret/other XAML overlays, and completion popup keep their existing
presentation paths. A text-rendering improvement is not evidence that those
other surfaces became equally fast.

In two new diagnostic processes, edit callback to first containing submission
fell to p50 0.9/1.0 ms for isolated input and 0.6/0.8 ms during 100 keys/s
(10k/1m). The fast bursts still had only 0–1 XAML Rendered callbacks inside the
observation window, while text was already being observed through the direct
surface. This supports bypassing the deferred XAML callback as the reason for
the improvement.

There were about five submissions per character because the existing viewport
updates remain. Across the mixed diagnostic workloads, drawing had p50
0.335/0.390 ms and Present CPU time 0.041/0.045 ms. Extra drawing/logging work
can increase input queue delay: the logging-enabled 1m stress run had a 42.4 ms
total median and 155.3 ms p95, much worse than its logging-disabled result below.
These diagnostic samples must not replace the final speed comparison.

See [10k direct-submission stages](results/2026-11-20-frames-after-10k.json) and
[1m](results/2026-11-20-frames-after-1m.json). All six bursts per process passed
the association checks, and every isolated observation had one matching edit.

## Capture and timing limits

Every capture now records its monotonic start/end and probe rectangle. In the
baseline isolated insertion runs, the positive capture itself took about
15.7 ms; Draw end to that capture's start was about 15 ms. The previous ~30 ms
Draw-to-observation interval therefore includes a substantial capture operation.
The capture can sample pixels during that interval; subtracting its whole
duration does not yield an exact physical display latency.

`CompositionTarget.Rendered` is an app-side XAML frame event, and a returned
`CanvasSwapChain.Present` is a CPU submission point. Neither is a physical
presentation timestamp. See the official
[Rendered event contract](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.media.compositiontarget.rendered?view=windows-app-sdk-1.8).
The final comparison continues to use the same SendInput-to-positive-desktop-
capture endpoint for both builds. Diagnostic logging is excluded from it.

## Logging-disabled comparison

Control is the retained native implementation through `5778263`; updated is
that same native source plus the status metrics from `f1307a7` and the renderer
changes above. The Monaco shell is excluded from both builds. There were two
fresh processes per variant/document size, reversing variant order in the second
run. No builds, profilers or other UI tests ran during the eight final cases.
All burst text checks passed. The desktop was 96 DPI. Capture durations across
the eight processes had p50 15.67–16.05 ms and p95 17.36–17.56 ms.

Each isolated operation/warm completion has 80 samples. Each rate has 192
character samples from six correlated bursts. Times are nearest-rank **p50 /
p95 ms**, SendInput to the first desktop capture containing the result:

| Document | Operation | Previous native | Direct native text |
| --- | --- | ---: | ---: |
| 10,058 | Single key | 37.5 / 45.8 | 18.0 / 23.7 |
| 10,058 | Backspace | 33.3 / 49.9 | 16.8 / 17.4 |
| 10,058 | Continuous 20 keys/s | 32.7 / 35.9 | 16.0 / 17.2 |
| 10,058 | Continuous 100 keys/s | 128.9 / 258.4 | 28.7 / 53.0 |
| 10,058 | Warm completion | 54.5 / 68.8 | 56.3 / 70.9 |
| 1,000,082 | Single key | 37.9 / 50.1 | 17.9 / 25.5 |
| 1,000,082 | Backspace | 34.7 / 65.2 | 16.7 / 18.5 |
| 1,000,082 | Continuous 20 keys/s | 32.7 / 47.7 | 15.7 / 18.0 |
| 1,000,082 | Continuous 100 keys/s | 137.1 / 275.1 | 26.9 / 42.6 |
| 1,000,082 | Warm completion | 59.3 / 75.3 | 61.0 / 74.1 |

The isolated text endpoints are now close to the observer's refresh-frame
resolution. Completion remains on its existing path and did not improve in
this comparison. The separately recorded first explicit completion is warmed
by prefix typing and has only two samples; it is not a cold-start result.

See [summary, metadata, capture durations and assembly hashes](results/2026-11-20-swapchain.json),
[raw pixel samples](results/2026-11-20-swapchain-samples.csv), and
[diagnostic build hashes](results/2026-11-20-frame-builds.json).
This is not a fresh Monaco comparison; the earlier Monaco measurements should
not be treated as a simultaneous head-to-head result.

## Reproduction

Build a fresh native master `938fc20` archive with the native changes through
`5778263`, excluding the Monaco host. The updated build additionally uses the
current `ProjectedTextRenderer.cs` and `DocumentStatusPresenter.cs`. Keep the
archived control unchanged. Both builds use managed x64 Release,
`PublishAot=false`, `PublishTrimmed=false`, the same pinned Win2D package,
Consolas 14, plain CRLF documents and no wrapping.

Use isolated portable appdata and unique benchmark IPC identities as described
in the README, then run `Run-Notification.ps1` with a fresh output directory
and 40 samples. Supply `provenance.json` naming both sources and run
`summarize-notification.mjs` with a new result prefix. The summary includes
assembly hashes and the hash of `../changes.patch`.

For diagnostics enable key/input/render logging, run `Trace.ps1`, then
`frame-summary.mjs` as described in the [README](README.md#frame-and-capture-timing).
In the new path, the frame summary uses direct submission records for character
coverage and keeps XAML/Canvas events separate. Multiple submissions/characters
may share one observed desktop frame; they are not independent samples.

## Validation and remaining limits

The native Release build and benchmark harness built successfully. Eight native
UI tests passed without skips: actual Japanese IME convert/commit/cancel,
Unicode/grapheme deletion with CRLF save, multiple occurrences, Undo/Redo, date
insertion, folding, horizontal scrolling/wrapping, and duplicate-window text.
Two additional accessibility tests passed: read/write ValuePattern and empty
range geometry, and absence of a duplicate native edit control in automation.
The retained tree also built in Debug, with all 13 status presenter tests
passing. Existing unrelated analyzer warnings remain. All five Monaco
JavaScript tests and the actual Debug Monaco input/save/host-history/duplicate-
window smoke check passed without JavaScript runtime errors.

GPU device-loss recovery and fractional/mixed-DPI monitors were handled in the
implementation but not physically exercised in these runs. GPU memory and
energy use were not measured: the new surface adds swap-chain buffers and
retains the underlying Canvas draw path. XAML overlays and popup latency,
syntax-heavy documents, LSP completion, ARM64, AOT and other refresh rates still
need separate measurements before generalizing these results.
