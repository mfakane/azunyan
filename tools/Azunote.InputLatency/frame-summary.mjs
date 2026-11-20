import fs from 'node:fs';
import path from 'node:path';

const [directory, output] = process.argv.slice(2);
if (!output) throw new Error('frame-summary.mjs traceDirectory output.json');
const read = name => JSON.parse(fs.readFileSync(path.join(directory, name), 'utf8'));
const metadata = read('metadata.json');
const trace = read('trace-summary.json');
const samples = read('samples.json');
const captures = read('capture-spans.json');
const ms = (a, b) => (b - a) * 1000 / metadata.stopwatchFrequency;
const direct = trace.presents?.length > 0;
const draws = (direct ? trace.presents.map(present => ({ ...present, draw: present.present })) : trace.draws)
  .filter(draw => Number.isFinite(draw.drawEndedTicks));
if (!draws.length) throw new Error('Requires frame-instrumented native draw records.');
const stats = values => {
  const sorted = values.filter(Number.isFinite).sort((a, b) => a - b);
  return { count: sorted.length, p50: sorted[Math.ceil(sorted.length * .5) - 1],
    p95: sorted[Math.ceil(sorted.length * .95) - 1], max: sorted.at(-1) };
};
function captureFor(sample) {
  const span = captures.spans.findLast(span => span.EndedTicks <= sample.observedTicks);
  // Reject an observation that cannot be tied closely to a recorded capture.
  return span && ms(span.EndedTicks, sample.observedTicks) < 5 ? span : undefined;
}
function stages(sample, input, draw, keyTicks) {
  const capture = captureFor(sample);
  return { operation: sample.operation, sample: sample.sample, input: input?.input,
    draw: draw?.draw, keyTicks, inputTicks: input?.startTicks,
    drawEndedTicks: draw?.drawEndedTicks, captureStartedTicks: capture?.StartedTicks,
    captureEndedTicks: capture?.EndedTicks,
    sendToKeyMs: keyTicks ? ms(sample.sentTicks, keyTicks) : undefined,
    sendToInputMs: input ? ms(sample.sentTicks, input.startTicks) : undefined,
    textToDrawMs: input && draw ? ms(input.startTicks, draw.drawEndedTicks) : undefined,
    drawToCaptureStartMs: draw && capture ? ms(draw.drawEndedTicks, capture.StartedTicks) : undefined,
    drawToCaptureEndMs: draw && capture ? ms(draw.drawEndedTicks, capture.EndedTicks) : undefined,
    captureMs: capture ? ms(capture.StartedTicks, capture.EndedTicks) : undefined,
    captureEndToObservedMs: capture ? ms(capture.EndedTicks, sample.observedTicks) : undefined,
    totalMs: sample.milliseconds };
}
const isolated = samples.filter(sample => ['single-key', 'backspace'].includes(sample.operation)).map(sample => {
  const matches = trace.inputs.filter(input => input.kind === (sample.operation === 'single-key' ? 'native-text' : 'key-edit')
    && input.keyTicks >= sample.sentTicks && input.startTicks <= sample.observedTicks);
  if (matches.length !== 1) return { operation: sample.operation, sample: sample.sample, matches: matches.length };
  const input = matches[0];
  const draw = draws.find(draw => draw.input === input.input && draw.drawEndedTicks <= sample.observedTicks);
  return stages(sample, input, draw, input.keyTicks);
});
const characters = [], bursts = [];
for (const operation of ['continuous-20keys-s', 'continuous-100keys-s']) {
  const selected = samples.filter(sample => sample.operation === operation);
  for (const burst of [...new Set(selected.map(sample => Math.floor(sample.sample / 32)))]) {
    const sent = selected.filter(sample => Math.floor(sample.sample / 32) === burst).sort((a, b) => a.sample - b.sample);
    if (sent.length !== 32) throw new Error(`Incomplete burst: ${operation} ${burst}`);
    const first = sent[0].sentTicks, last = sent.at(-1).observedTicks;
    const keys = trace.keyEvents.filter(key => key.key === 'M' && key.ticks >= first && key.ticks <= last);
    const changes = trace.inputs.filter(input => input.kind === 'native-text' && input.startTicks >= first && input.startTicks <= last);
    // Ordinal association is valid only for this exact append-only ASCII burst.
    // Never infer it from latestKey during coalescing or IME composition.
    const matched = keys.length === 32 && changes.length === 32 && changes.every((input, index) =>
      input.changeStart === 32 + index && input.changeEnd === input.changeStart
      && input.newTextLength === 1 && input.caret === 33 + index && input.startTicks >= sent[index].sentTicks)
      && keys.every((key, index) => key.ticks >= sent[index].sentTicks);
    const burstDraws = draws.filter(draw => draw.drawStartedTicks >= first && draw.drawEndedTicks <= last);
    const frames = trace.xamlFrames.filter(frame => frame.ticks >= first && frame.ticks <= last);
    bursts.push({ operation, burst, matched, keyCount: keys.length, textChangeCount: changes.length,
      drawCount: burstDraws.length, xamlFrameCount: frames.length,
      firstInvalidationMs: stats(burstDraws.map(draw => draw.firstInvalidationMs)),
      invalidationsPerDraw: stats(burstDraws.map(draw => draw.invalidations)),
      xamlFrameMs: stats(frames.map(frame => frame.frameMs)),
      draws: burstDraws.map(draw => ({ draw: draw.draw, caret: draw.caret, input: draw.input,
        offsetMs: ms(first, draw.drawEndedTicks), invalidations: draw.invalidations,
        firstInvalidationMs: draw.firstInvalidationMs, lastInvalidationMs: draw.lastInvalidationMs })) });
    if (!matched) continue;
    sent.forEach((sample, index) => {
      // A newer frame can contain several characters that never had their own
      // Draw. Require the frame's snapshot length and caret to agree with the
      // known append-only prefix before assigning it to those characters.
      const draw = burstDraws.find(draw => draw.caret >= 33 + index && draw.caret <= 64
        && draw.snapshotLength === metadata.characters + draw.caret - 32
        && draw.drawStartedTicks >= changes[index].startTicks && draw.drawEndedTicks <= sample.observedTicks);
      characters.push({ burst, ...stages(sample, changes[index], draw, keys[index].ticks) });
    });
  }
}
const groups = Object.fromEntries(['single-key', 'backspace', 'continuous-20keys-s', 'continuous-100keys-s'].map(operation => {
  const rows = [...isolated, ...characters].filter(row => row.operation === operation);
  return [operation, Object.fromEntries(['sendToKeyMs', 'sendToInputMs', 'textToDrawMs', 'drawToCaptureStartMs',
    'drawToCaptureEndMs', 'captureMs', 'captureEndToObservedMs', 'totalMs'].map(field => [field, stats(rows.map(row => row[field]))]))];
}));
fs.writeFileSync(output, JSON.stringify({ metadata, surface: direct ? 'swapchain' : 'canvas',
  note: 'Diagnostic logging and XAML Rendered listener enabled. XAML events are not display presentation. Capture start/end bound the capture operation, not physical visibility. Burst character samples share draws and are correlated.',
  submission: { drawMs: stats(draws.map(draw => draw.drawMs)), presentMs: stats(draws.map(draw => draw.presentMs)) },
  groups, bursts, isolated, characters }, null, 2) + '\n');
console.log(JSON.stringify({ groups, bursts: bursts.map(({ draws, ...burst }) => burst) }, null, 2));
