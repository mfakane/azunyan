# Completion list realization

The completion ListView now uses an ItemsStackPanel with CacheLength=0. This
keeps its virtualized data source and existing Popup host, selection, automation
names and highlighted labels, while removing the requested offscreen container
buffer. Candidate generation and the 100-candidate limit are unchanged.

The default ItemsStackPanel cache length is four viewport lengths: two on either
side. Reducing it trades prefetched offscreen containers for less startup work;
containers are still created as navigation/scrolling brings items into view.
See Microsoft's [CacheLength documentation](https://learn.microsoft.com/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.controls.itemsstackpanel.cachelength).
No exact realized-container count or memory reduction was measured here.

## Final desktop observations

Values are **p50 / p95 milliseconds**, SendInput to the first GDI capture
containing the result. There are 80 single-key, Backspace and warm-completion
samples per variant/size, and 192 correlated character observations per burst
rate. Every case completed and verified the exact burst text.

| Characters | Operation | Control | CacheLength=0 |
| ---: | --- | ---: | ---: |
| 10,058 | Single key | 18.5 / 24.6 | 18.9 / 24.7 |
| 10,058 | Backspace | 16.8 / 17.8 | 16.7 / 17.5 |
| 10,058 | Continuous 20 keys/s | 16.2 / 17.5 | 15.9 / 18.0 |
| 10,058 | Continuous 100 keys/s | 23.6 / 43.4 | 23.2 / 37.9 |
| 10,058 | Warm completion | 48.4 / 61.1 | 47.1 / 61.0 |
| 1,000,082 | Single key | 18.2 / 24.2 | 17.8 / 23.9 |
| 1,000,082 | Backspace | 16.7 / 33.0 | 16.7 / 33.1 |
| 1,000,082 | Continuous 20 keys/s | 16.2 / 17.4 | 16.4 / 18.1 |
| 1,000,082 | Continuous 100 keys/s | 22.1 / 33.5 | 23.1 / 37.1 |
| 1,000,082 | Warm completion | 49.7 / 58.5 | 47.8 / 55.8 |

The pooled warm median difference is small: 1.3 ms at 10k and 2.0 ms at 1m.
The two 1m process-round medians both favored the candidate (49.35→47.64 and
51.32→47.75 ms). At 10k the sign reversed (50.98→45.07, then 45.66→49.35 ms).
This is modest evidence at 1m, not a repeatable 6 ms speedup across documents.
The first explicit completion did not improve in these two samples per group;
that endpoint needs more runs to assess. Ordinary typing changes are variation
in these runs, not an asserted consequence of the completion buffer setting.

The main presentation delay remains. This is a small list-startup tuning,
not evidence that the WinUI/DWM scheduling delay has been resolved.
Results, hashes and per-process metadata are in
[the JSON](results/2026-11-20-realization.json), with individual timing samples
in [the CSV](results/2026-11-20-realization-samples.csv).

## Experiments

An initial prototype moved PopupBorder from PopupHost into the CompletionPopup
UserControl's Content, positioned inside a Canvas over EditorHost. It retained
the same ListView, candidate data and label generation. In one 20-warm-sample
1m-character DXGI case, detection measured 50.8 / 58.3 ms p50/p95; a subsequent
fresh control measured 53.0 / 67.9 ms. This did not establish a useful reduction
in the remaining presentation delay, and would additionally require edge
placement and focus/pointer validation. The prototype was removed before the
final comparison. The final editor still uses PopupHost.

A separate 20-sample DXGI case with only CacheLength=0 measured 48.5 / 57.1 ms.
These three cases were exploratory, in the order above, not reversed-order
acceptance results. Their metadata/statistics and the overlay patch hash are
retained in the final JSON's exploratory section. Local raw files and rejected
overlay patch remain in `artifacts/completion-overlay`.

## Separate presentation traces

After the final pixel comparison, each binary ran eight warm 1m requests with
key/input/render logging and DXGI capture. All eight requests matched per
binary, and each containing desktop frame reported AccumulatedFrames=1.
Median stages, which must not be added, were:

| Stage | Control | CacheLength=0 |
| --- | ---: | ---: |
| Provider request marker to ready | 0.154 ms | 0.138 ms |
| Show method | 2.145 ms | 2.071 ms |
| Show return to first global Rendered callback | 7.871 ms | 7.375 ms |
| First global Rendered callback's FrameDuration | 6.971 ms | 6.710 ms |
| Show return to containing desktop image update | 37.464 ms | 30.730 ms |
| Desktop image update to detection | 1.918 ms | 1.786 ms |

These traces do not establish a substantial UI-thread CPU reduction: Show and
global frame durations are close. Frame scheduling and run variation remain
mixed into the desktop-update difference; the separate eight-sample traced
latency difference must not replace the final 80-sample results above. Neither
trace redrew unchanged native text during warm completion: every request had
zero RenderViewport preparations and zero native text swap-chain presents.
The global Rendered callback does not certify presentation of this popup.

See [the trace result](results/2026-11-20-realization-trace.json). Raw logs are in
`artifacts/completion-overlay/trace-control` and `trace-updated`. Both isolated
settings files were restored to logging-disabled settings afterwards.

## Reproduction and verification

Control is the exact native binary from the preceding popup and desktop capture
comparisons: native shell `938fc20` and Core/WinUI/status implementation at
`778f679`. `69299df` only changed diagnostics. Updated uses the same shell and
components at `69299df` plus the five-line ItemsPanel change recorded in
`artifacts/completion-overlay/changes.patch`.

Both are managed x64 Release, PublishAot=false, PublishTrimmed=false, SDK 2.6.5,
the same pinned Win2D, Consolas 14, CRLF text, no wrapping and 96 DPI, on Windows
10.0.26300 and .NET 10.0.15. The final comparison uses GDI for compatibility
with previous native before/after runs. GDI observations and DXGI desktop-update
timestamps are distinct endpoints; neither measures physical display response.

Use Prepare.ps1 with native shell `938fc20` and the respective native editor
revision, then Run-Notification.ps1 with 40 samples. Set provenance.json to name
the two builds and retain ../changes.patch before running
summarize-notification.mjs. This runs eight cases, two processes per variant
and size, reversing variant order in round two. Logging is disabled for those
cases; no builds, UI tests or profilers run during them. Burst samples are
correlated within each 32-character sequence. Ordinary background desktop
applications remain active.

The candidate Release build passed with the existing unrelated CA1859 menu
warning. Two opt-in UI tests passed without skips: completion navigation to an
offscreen last candidate, acceptance, reopening, live narrowing, switching
documents, Escape and Tab; and Unicode input, grapheme deletion, Undo/Redo and
CRLF save. The rejected overlay had only a pixel-workload smoke run and visual
inspection, not this acceptance coverage.
The final summary processed all eight actual cases, and a separate validation
confirmed all 2,504 sample operation/IDs were unique within their case and had
ordered send/observation clocks. The final candidate screenshot was visually
checked for the expected labels, highlighting and detail pane.

Fast pointer/wheel scrolling, pointer acceptance, an active IME with the list
open, Narrator, other DPI/themes, ARM64, AOT and CPU/GPU/energy use were not
separately validated. Removing the prefetch buffer can increase realization
work during scrolling; the navigation/reopen test checks correctness rather
than scrolling smoothness.
