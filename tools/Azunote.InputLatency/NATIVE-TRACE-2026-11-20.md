# Native input pipeline, 2026-11-20

Instrumented master `938fc20` with input IDs, monotonic timestamps and stage
timings. Same machine, documents and managed Release flags as the comparison.
Detailed logging was enabled, so these are diagnostic observations rather than
a replacement for the logging-disabled baseline. All burst text checks passed.

Two runs (one per size), with 20 measured isolated insertions and backspaces
each, correlated sender timestamps with editor events. Each isolated sample had
exactly one matching input operation. Times below are medians in milliseconds;
stage medians need not sum to the median total.

| Stage, isolated insertion | 10,058 characters | 1,000,082 characters |
| --- | ---: | ---: |
| SendInput to editor key callback | 2.50 | 3.11 |
| Key callback to editor TextChanged callback | 12.68 | 15.02 |
| TextChanged callback to first Canvas draw completion | 4.81 | 29.34 |
| Canvas draw completion to first observed desktop glyph | 31.72 | 24.89 |
| SendInput to observed glyph | 54.62 | 72.92 |

Canvas draw completion is not presentation. The last stage includes compositor
scheduling and approximately one refresh frame of capture quantization. Native
TextChanged is asynchronous; the key callback's latest-key ID is not a promised
one-to-one correspondence for composition or coalesced burst events.

In the mixed workload (including bursts and resets), small-document text changes
spent p50 0.058 ms before `input-document-applied`, 0.363 ms in the first render
preparation and 0.130 ms in the first Canvas draw. The large-document first render
started at p50 20.495 ms after the TextChanged callback. This points to work before
render preparation rather than the text drawing loop alone.

A second large-document run added finer stages (10 isolated samples per
operation, plus the same bursts). Across its 113 native text callbacks:

| Cumulative time from TextChanged | p50 ms | p95 ms |
| --- | ---: | ---: |
| Document applied | 0.078 | 0.205 |
| Input window synchronization checked | 22.037 | 32.143 |
| Automation notification finished | 22.058 | 32.165 |
| First render started | 22.081 | 32.187 |

The expensive interval contains `IsInputWindowSynchronized`. Its fallback calls
`SlidingInputWindowCalculator.Calculate`, whose alignment asks
`TextSnapshot.IsTextElementBoundary`. That method materializes the snapshot and
`UnicodeText.IsTextElementBoundary` parses grapheme starts for the complete
document. This is a concrete candidate for removing repeated whole-document
work. Timing narrows the interval; an isolated change and logging-disabled
remeasurement are still required to establish a speedup.

Some burst operations never receive an individual draw because newer frames
replace them. They are counted as inputs without draws, not as dropped keys.
First-draw summaries include only operations with an observed draw. The trace
summary retains that count and does not substitute later input IDs.

[Stage summaries and isolated samples](results/2026-11-20-native-trace.json).
Raw logs, pixel samples and screenshots remain in
`artifacts/native-input-trace/{correlated-10k,correlated-1m,detailed-1m}/`.
See the [tracing instructions](README.md#native-pipeline-tracing) to reproduce.
