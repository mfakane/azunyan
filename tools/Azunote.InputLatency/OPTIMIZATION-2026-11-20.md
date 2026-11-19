# First native editor optimizations, 2026-11-20

Two focused changes improve the native editor without replacing its renderer:

1. Remove completion list item transitions, so candidates become visible without
   an entrance animation. Candidate construction, selection and acceptance are
   unchanged.
2. Avoid whole-document grapheme segmentation for unambiguous ASCII boundaries.
   `TextSnapshot.IsTextElementBoundary` reads adjacent tree characters directly.
   `UnicodeText.GetTextElementRange` handles an ASCII character locally when its
   neighbors prove both boundaries. Unicode-adjacent cases and CRLF clusters use
   the existing segmenter. This also speeds the common Backspace/Delete path.

The second change follows the measured input-window synchronization hotspot in
the [native trace](NATIVE-TRACE-2026-11-20.md), rather than assuming indentation
inference is the largest cost. Indentation/status refresh caching has not been
changed in this iteration.

## Logging-disabled screen measurements

Same desktop, managed Release build flags, text, font and pixel endpoint as the
[original comparison](RESULTS-2026-11-20.md). Fresh control processes use unchanged
master `938fc20`. Optimized builds use that master plus tracing code (disabled),
completion transition removal and the two Core fast paths. The application
instance name alone differs to isolate benchmark launches.

Each case is one process with 40 measured insertions, 40 backspaces, 40 warm
completion requests and three 32-character bursts per rate (96 correlated
character observations). The intermediate animation-only case ran first, followed
by the 10k control, final 1m optimized, 1m control, and final 10k optimized cases.
This is a focused follow-up, not a randomized multi-session study. Values are
nearest-rank **p50 / p95 milliseconds**; lower is faster.

| Document | Operation | Fresh master control | Both optimizations |
| --- | --- | ---: | ---: |
| 10,058 characters | Single key | 53.2 / 60.9 | 52.9 / 61.0 |
| 10,058 characters | Backspace | 33.7 / 50.6 | 33.6 / 50.3 |
| 10,058 characters | Continuous 20 keys/s | 49.6 / 53.8 | 50.9 / 65.8 |
| 10,058 characters | Continuous 100 keys/s | 136.0 / 302.4 | 135.8 / 260.4 |
| 10,058 characters | Warm completion | 123.3 / 139.2 | 56.1 / 70.4 |
| 1,000,082 characters | Single key | 74.1 / 89.5 | 54.5 / 66.1 |
| 1,000,082 characters | Backspace | 66.6 / 67.4 | 33.8 / 66.5 |
| 1,000,082 characters | Continuous 20 keys/s | 234.0 / 750.8 | 49.5 / 67.1 |
| 1,000,082 characters | Continuous 100 keys/s | 503.3 / 692.7 | 200.1 / 369.6 |
| 1,000,082 characters | Warm completion | 133.5 / 158.2 | 59.3 / 71.9 |

All final bursts passed exact text verification. The animation-only 10k case
measured completion **54.4 / 65.4 ms**, versus **123.3 / 139.2 ms** with the
transitions. Its typing medians were essentially unchanged, supporting the
attribution of the large-document typing improvement to the Core change.

Small-document typing remains around 53 ms, versus around 20 ms for the earlier
Monaco prototype. No small-document typing improvement is established here, and
the 20 keys/s tail was worse in this run. The capture observer has approximately
one refresh frame of quantization. The large-document sustained-input backlog
is substantially smaller, but the 100 keys/s stress case still accumulates lag.
The measured 1m Backspace p95 also remains around 67 ms despite the lower median.

## Validation and limits

- Core suite: 197 passed, including every ASCII pair next to Unicode, combining
  marks, Prepend, Japanese, emoji/ZWJ, flags, CRLF, controls and unpaired surrogates.
  Expected grapheme boundaries and deletion ranges come from .NET `StringInfo`.
- Debug Monaco application and isolated native managed Release application built
  successfully, with the existing CA1859 menu parameter warning.
- These pixel workloads type ASCII in plain text. Actual Japanese IME composition,
  Native AOT, ARM64 and syntax/LSP workloads have not been revalidated.
- The fast paths are deliberately narrow. Unicode-neighbor cases still incur
  the original whole-document segmentation cost.

## Reproduction and evidence

[Raw follow-up samples, metadata and summaries](results/2026-11-20-optimization.json).
Local builds, screenshots and a patch against master are in
`artifacts/native-input-trace/`. The recorded patch's SHA-256 is in the JSON.
Use a fresh archived master prepared with `Prepare.ps1`; apply this branch's
changes to the two editor tracing files, `CompletionPopup.xaml`/`.xaml.cs`,
`TextSnapshot.cs`, and `UnicodeText.cs`, then rebuild with the same flags. Keep
`debug.logging` empty. Run the harness directly, for example:

```powershell
tools/Azunote.InputLatency/bin/Release/net10.0-windows/Azunote.InputLatency.exe master <isolated-Azunote.exe> 1000000 artifacts/optimized-1m 40
node tools/Azunote.InputLatency/summarize-optimization.mjs artifacts/native-input-trace
```

The summary script expects the five case directory names used for this report.
Do not overwrite the archived original comparison builds with optimized files.
