# Earlier native input notification and status reuse, 2026-11-20

Single-key visibility fell from about 53–55 ms to 37 ms, and continuous typing
at 20 keys/s from about 50 ms to 33 ms in both document sizes. The 1m-character
100 keys/s stress workload also improved. Small-document stress typing and
immediate Backspace in the large document were worse in this run; this change
does not establish an improvement for those operations.

## Changes

`AzunyanTextInputWindow` observes `TextChanging` and queues a single native-text
flush for the current generation. The existing `TextChanged` handler remains as
a fallback, using the same replacement and selection conversion. Updating the
native window invalidates pending flushes, and a queued callback verifies its
generation before applying anything. Native text is compared with its mirror,
so the later platform notification does not apply the same edit twice.

The callback is queued because `TextChanging` is synchronous and can occur while
visual-tree changes are forbidden. See the official
[TextBox.TextChanging contract](https://learn.microsoft.com/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.controls.textbox.textchanging).
Document and visual updates occur after that callback returns, not inside it.

`DocumentStatusPresenter` retains the indentation display for the current
immutable snapshot and indentation settings. Repeated text/selection refreshes
and caret movement reuse it. A new snapshot, indent size, tab width or input mode
invalidates the result. Each edited snapshot still performs its initial
whole-document inference; this is reuse rather than incremental inference.

No renderer scheduling change was adopted. The diagnostic run put small-document
render preparation at p50 0.230 ms and first Canvas draw completion at 2.248 ms
after the native notification for isolated input. The remaining draw-to-screen
observation interval includes presentation and capture quantization, so this
trace does not justify attributing all of it to the renderer or inserting a
render debounce.

## Screen measurements

Control is the native master archive `938fc20` with the tracing, completion and
Core changes from `50b24b7`, excluding the Monaco shell. Updated is that same
native source plus the two changes above. The previous comparison's original
master is not the control in this table.

Same desktop, plain CRLF documents, Consolas 14, DPI 96, x64 managed Release,
`PublishAot=false`, `PublishTrimmed=false`, no diagnostic logging. Two fresh
processes per variant/document size, reversing variant order in the second run.
No builds or other UI tests ran during these eight final cases. Normal desktop
background applications remained running. All bursts passed exact text checks.

Times are nearest-rank **p50 / p95 milliseconds**, SendInput to first desktop
capture containing the result. There are 80 samples per isolated operation and
warm completion, or 192 character samples from six correlated bursts per rate.
Capture itself had p50 15.6–15.9 ms and p95 17.4–17.7 ms, approximately a refresh
frame of observation quantization.

| Document | Operation | Previous native control | Updated native |
| --- | --- | ---: | ---: |
| 10,058 characters | Single key | 52.5 / 59.2 | 37.5 / 48.6 |
| 10,058 characters | Backspace | 33.7 / 49.9 | 33.2 / 49.1 |
| 10,058 characters | Continuous 20 keys/s | 49.7 / 51.0 | 33.3 / 35.7 |
| 10,058 characters | Continuous 100 keys/s | 138.3 / 273.4 | 149.0 / 297.8 |
| 10,058 characters | Warm completion | 55.1 / 68.6 | 55.7 / 70.3 |
| 1,000,082 characters | Single key | 55.3 / 68.1 | 37.4 / 44.6 |
| 1,000,082 characters | Backspace | 33.4 / 50.5 | 47.6 / 66.7 |
| 1,000,082 characters | Continuous 20 keys/s | 50.4 / 68.1 | 33.1 / 49.7 |
| 1,000,082 characters | Continuous 100 keys/s | 325.7 / 760.0 | 140.2 / 253.5 |
| 1,000,082 characters | Warm completion | 64.8 / 78.9 | 63.1 / 74.0 |

Large-document stress results varied substantially between control processes:
p50 229.8 and 539.5 ms, compared with updated 134.8 and 143.8 ms. Treat this as
evidence for these workloads, not a general throughput guarantee.

Backspace is sent immediately after the inserted glyph becomes visible. Earlier
paint also moves this next key earlier in the pending native work. Its result is
not an idle-Backspace measurement; nevertheless the worse observed 1m deletion
latency is retained in the table and its cause has not been isolated. The small
100 keys/s stress case also remains a target for further work. Normal typing
gains were prioritized while preserving all recorded characters.

The earlier Monaco prototype measured about 20 ms for small-document isolated
typing. Monaco was not rerun in this follow-up, and parity has not been reached.

## Diagnostic evidence and verification

A separate logging-enabled, notification-only 10k run (10 isolated samples per
operation, before status caching) measured key callback to native input callback
at p50 4.065 ms, versus 12.681 ms in the earlier native trace. Its draw-to-capture
interval was p50 24.782 ms, including observer quantization. Do not add medians
from different stages to reconstruct the total or treat this diagnostic run as
the logging-disabled acceptance data. The `native-text-changed` log label now
also covers the earlier queued flush, not just the platform TextChanged event.

- Status presenter tests: 13 passed, including position updates and invalidation
  for changed text and every indentation setting.
- Related native UI tests: 5 passed. Coverage includes Unicode packets, selection
  replacement, grapheme deletion, undo/redo, Enter immediately followed by input,
  exact saved CRLF bytes, multi-caret typing and typing after F5 insertion.
- The fifth UI test uses the actual active Japanese IME: romaji preedit,
  conversion to `日本語`, commit, cancellation of a second preedit, and save. This
  verifies that profile/flow; other IMEs and candidate settings remain untested.
- An existing line-shortcut UI test failed at duplication in both updated and
  unchanged control builds at the same assertion. It is recorded separately,
  not counted as a passed test or fixed in this change.
- Native managed Release and Debug prototype builds passed with the existing
  CA1859 menu parameter warning. Monaco protocol tests: 5 passed; actual WebView2
  save/Unicode/undo/redo/duplicate-window smoke test passed.

Native AOT, ARM64, accessibility announcements and other composition flows were
not revalidated. The benchmark is ASCII plain text; syntax/LSP workloads remain
outside these numbers.

## Data and reproduction

- [Final metadata, assembly hashes and summaries](results/2026-11-20-notification.json).
- [Final raw character samples](results/2026-11-20-notification-samples.csv).
- [Diagnostic stage and isolated input samples](results/2026-11-20-notification-trace.json).

Native source, logs, screenshots and the patch against `50b24b7` are under
`artifacts/input-notification/`. The patch hash is retained in the summary. The
`pilot-10k`, `trace-10k`, `early-1m`, `control-10k` and `control-1m` directories
are excluded from the final summary; exploratory runs could overlap development
build activity. Only `final/final1-*` and `final/final2-*` enter the final table.

Prepare an isolated native control as described in the previous report, retain
that build, then build a separate native copy with the two files changed here.
Both executables need their own marked portable appdata and logging disabled.
Build the harness before measuring, then run:

```powershell
pwsh tools/Azunote.InputLatency/Run-Notification.ps1 -ControlExecutable <previous-native.exe> -UpdatedExecutable <updated-native.exe> -OutputDirectory artifacts/input-notification/final
node tools/Azunote.InputLatency/summarize-notification.mjs artifacts/input-notification/final
```

For alternate paths, place `changes.patch` next to the final case directory or
adjust the summary script's patch input. Use a new output directory for each run.
