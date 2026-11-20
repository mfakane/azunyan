# Native completion construction and word indexing

Warm explicit completion became faster in this native Azunote comparison.
For 1,000,082 characters, SendInput-to-desktop-capture p50 decreased from
62.5 to 51.9 ms and p95 from 73.9 to 58.5 ms. For 10,058 characters the measured
p50 decreased from 55.1 to 51.8 ms; that small difference should be interpreted
with the observer's roughly one-frame resolution in mind.

This improves repeated requests on unchanged text. It does not establish a
first-open or after-every-edit speedup, or parity with Monaco. The previous
[head-to-head comparison](HEAD-TO-HEAD-2026-11-20.md) measured Monaco warm
completion at 25.1 and 39.4 ms respectively; Monaco was not rerun here.

## Changes

- CompletionPopup now supplies completion data to the ListView and builds
  highlighted labels through a virtualized item template. It previously
  constructed a TextBlock and highlighted runs for every candidate before
  opening the popup, including offscreen rows. Recycled labels clear their
  old runs, share color brushes, and expose candidate labels as automation names.
- Newly populated lists explicitly scroll the selected first candidate into
  view. Without that correction, reopening after navigating to the last row
  could retain the previous scroll position; the UI regression test found it.
- DocumentWordCompletionProvider retains one word index for an immutable
  snapshot. Repeated requests and caret movement reuse the collected words;
  each request still computes its own prefix, range, filtering and ranking.
  A different snapshot rebuilds the index. The published dictionary is read-only
  and its reference is exchanged atomically for overlapping provider requests.
  Only one index and snapshot are retained per provider, rather than one per
  undo-history snapshot. Memory use was not benchmarked.
- Opt-in input diagnostics mark completion request, provider-ready timestamp,
  UI application and Show return. They do not claim presentation timestamps.

## Pixel results

Values are **p50 / p95 milliseconds**. Two processes per variant and size,
reversed order on the second round: 80 single-key, Backspace and warm-completion
samples, and 192 character observations from six correlated bursts per rate.

| Characters | Operation | Control | Updated |
| ---: | --- | ---: | ---: |
| 10,058 | Single key | 17.2 / 24.4 | 18.6 / 26.3 |
| 10,058 | Backspace | 16.7 / 17.9 | 16.8 / 18.6 |
| 10,058 | Continuous 20 keys/s | 16.2 / 17.5 | 16.0 / 17.5 |
| 10,058 | Continuous 100 keys/s | 24.9 / 35.7 | 23.4 / 46.7 |
| 10,058 | Warm completion | 55.1 / 71.7 | 51.8 / 61.4 |
| 1,000,082 | Single key | 19.0 / 25.2 | 18.3 / 25.0 |
| 1,000,082 | Backspace | 16.7 / 32.7 | 16.8 / 33.0 |
| 1,000,082 | Continuous 20 keys/s | 16.2 / 17.6 | 16.2 / 17.5 |
| 1,000,082 | Continuous 100 keys/s | 24.7 / 45.3 | 23.2 / 35.4 |
| 1,000,082 | Warm completion | 62.5 / 73.9 | 51.9 / 58.5 |

Ordinary input medians remain in the same observed range. The 10k stress-burst
p95 increased from 35.7 to 46.7 ms while the 1m p95 decreased. With only six
bursts per condition, these correlated tails do not establish a throughput
improvement or rule out a regression. All burst text checks passed.

The separately recorded first explicit request has only two observations per
condition and is not cold: prefix typing can warm provider/runtime state.
Its p50/p95 was 85.6/86.9 to 85.2/102.7 ms for 10k and 85.8/102.4 to
101.7/101.9 ms for 1m. These observations do not support a first-request gain.

See [summary, provenance, assembly hashes and metadata](results/2026-11-20-completion.json)
and [raw samples with send/capture ticks](results/2026-11-20-completion-samples.csv).
Capture durations are included in the summary. The endpoint is the first
desktop capture containing candidate text, not physical key-to-photon time.

## Diagnostic stages and remaining work

A separate exploratory 1m trace used eight warm requests per build with
key/input/render logging enabled. Stage medians below are separate distributions
and should not be added to reconstruct a median request.

| Stage | Control ms | Updated ms |
| --- | ---: | ---: |
| SendInput to request marker | 9.35 | 8.20 |
| Request marker to provider ready | 10.32 | 1.71 |
| Provider ready to UI application | 0.08 | 0.34 |
| UI application to Show return | 6.48 | 2.54 |
| Show method itself | 5.54 | 1.92 |
| Show return to first containing capture | 42.12 | 39.75 |

The request-to-ready interval includes scheduling and preparatory work, not
only word collection. Show return excludes deferred template realization,
layout and compositor work. Its remaining approximately 40 ms to observation
also includes capture quantization; it cannot all be attributed to XAML.
The next investigation should separate those stages rather than keep optimizing
candidate CPU time. See [paired diagnostic markers and samples](results/2026-11-20-completion-trace.json).

## Setup and reproduction

Control is the original native Release binary from the head-to-head run:
native shell `938fc209b99de622809ecc192e8bb7a9ac53624a` with complete Core/WinUI
and DocumentStatusPresenter at `60329531b1bb00b6b924d5fbdee2e37543fd3dd7`.
Those native sources are unchanged at parent `3a703a13fde4199470231d9cc1667a4d570ca505`.
Updated uses the same sources plus this commit's five production-file changes.
Both use Windows App SDK 2.6.5, the same pinned Win2D package, managed x64
Release, PublishAot=false, PublishTrimmed=false, .NET 10.0.15, Consolas 14,
plain CRLF text, no wrapping and 96 DPI. The visible Monaco application was
not substituted for the native comparison shell.

Use Prepare.ps1 with MasterRef `938fc20` and NativeEditorRef set to the control
or updated commit, then Run-Notification.ps1 with their isolated executables
and 40 samples. Place provenance.json beside builds.json naming both sources,
and the production diff in ../changes.patch, then run
summarize-notification.mjs with a new result prefix. See the [README](README.md).
Local source archives, builds and captures are in artifacts/completion-latency;
the control binary remains in artifacts/head-to-head-6032953.

Logging was disabled during all eight final pixel cases. No builds, UI tests
or profilers ran during them; normal desktop background applications remained.
Detailed logging was enabled only for separate traces after/before the final run.

## Validation

The isolated native Release application built successfully, with the existing
unrelated CA1859 menu-parameter warning. All five document-word provider tests
passed, including same-snapshot caret movement, replacement snapshots, returning
to an old snapshot and cancellation after a successful request.

Two opt-in UI tests passed without skips on the final binary. The completion
test checks candidate automation names, wrapping to and accepting an offscreen
last candidate, reopening after that navigation, live prefix narrowing, switching
to a different document's candidates, Escape and Tab acceptance. The other test
checks actual Unicode input, grapheme deletion, Undo/Redo and CRLF save.
Saved pixel captures also show the expected highlighted prefix and details pane.

Automatic-completion latency after edits, LSP completion, IME interaction with
an open list, pointer acceptance, Narrator behavior, other themes/DPI settings,
ARM64 and AOT were not separately measured in this iteration.
