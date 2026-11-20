import fs from 'node:fs';
import path from 'node:path';

// Pass a log slice containing one editor instance, and that run's metadata.json.
const [logPath, metadataPath, outputPath] = process.argv.slice(2);
if (!outputPath) throw new Error('trace-summary.mjs trace.log metadata.json output.json');
const { stopwatchFrequency } = JSON.parse(fs.readFileSync(metadataPath, 'utf8'));
const inputs = new Map();
const keys = new Map();
const keyEvents = [], draws = [], presents = [], xamlFrames = [];
for (const line of fs.readFileSync(logPath, 'utf8').split(/\r?\n/)) {
  const stamp = line.match(/^ticks=(\d+); (.*)$/);
  if (!stamp) continue;
  const message = stamp[2];
  const key = message.match(/^keydown key=(\w+); keySequence=(\d+)/);
  if (key) {
    keys.set(Number(key[2]), Number(stamp[1]));
    keyEvents.push({ key: key[1], sequence: Number(key[2]), ticks: Number(stamp[1]) });
  }
  const id = message.match(/\binput=(\d+)/)?.[1];
  if (!id || id === '0') continue;
  const values = Object.fromEntries([...message.matchAll(/\b(\w+)=(-?\d+(?:\.\d+)?)/g)]
    .map(match => [match[1], Number(match[2])]));
  if (message.startsWith('canvas-text-draw ')) draws.push({ ticks: Number(stamp[1]), ...values });
  if (message.startsWith('swapchain-text-presented ')) presents.push({ ticks: Number(stamp[1]), ...values });
  if (message.startsWith('xaml-rendered ')) xamlFrames.push({ ticks: Number(stamp[1]), ...values });
  if (message.startsWith('native-text-changed ') || message.startsWith('BEGIN key-edit-')) {
    inputs.set(id, { input: Number(id), kind: message.startsWith('BEGIN') ? 'key-edit' : 'native-text',
      startTicks: Number(stamp[1]), keyTicks: keys.get(values.latestKey ?? values.keySequence),
      keyToInputMs: values.keyElapsedMs ?? values.keyQueueMs });
    if (message.startsWith('native-text-changed ')) {
      const range = message.match(/oldRange=\[(\d+)\.\.(\d+)\)/);
      Object.assign(inputs.get(id), { newTextLength: values.newTextLength,
        changeStart: range ? Number(range[1]) : undefined, changeEnd: range ? Number(range[2]) : undefined,
        caret: Number(message.match(/selection=Caret\((\d+)\)/)?.[1]) });
    }
  }
  const row = inputs.get(id);
  if (!row) continue;
  if (/\brender-start;/.test(message)) row.renderCount = (row.renderCount ?? 0) + 1;
  if (message.startsWith('canvas-text-draw ')) row.drawCount = (row.drawCount ?? 0) + 1;
  if (message.startsWith('input-document-applied ')) row.documentAppliedMs = values.inputElapsedMs;
  if (message.startsWith('input-window-checked ')) row.windowCheckedMs = values.inputElapsedMs;
  if (message.startsWith('input-automation-notified ')) row.automationNotifiedMs = values.inputElapsedMs;
  if (message.startsWith('input-dispatched ')) row.dispatchedMs = values.inputElapsedMs;
  // Keep the first render/draw for this input; later provider/caret draws must not replace it.
  if (/\brender-start;/.test(message) && row.renderStartMs === undefined)
    row.renderStartMs = values.inputElapsedMs;
  if (/\brender-finished;/.test(message) && row.renderPrepareMs === undefined)
    row.renderPrepareMs = values.elapsedMs;
  if (message.startsWith('canvas-text-draw ') && row.drawMs === undefined) {
    row.firstDrawMs = values.inputElapsedMs;
    row.canvasQueueMs = values.queueMs;
    row.drawMs = values.drawMs;
    row.drawEndTicks = values.drawEndedTicks ?? Number(stamp[1]);
  }
}
const rows = [...inputs.values()];
if (!rows.length) throw new Error('No instrumented input records in this log slice.');
function stats(values) {
  values.sort((a, b) => a - b);
  return { count: values.length, p50: values[Math.ceil(values.length * .5) - 1],
    p95: values[Math.ceil(values.length * .95) - 1], max: values.at(-1) };
}
const groups = {};
for (const kind of ['native-text', 'key-edit']) {
  const selected = rows.filter(row => row.kind === kind);
  groups[kind] = Object.fromEntries(['keyToInputMs', 'documentAppliedMs', 'windowCheckedMs', 'automationNotifiedMs', 'dispatchedMs',
    'renderStartMs', 'renderPrepareMs', 'firstDrawMs', 'canvasQueueMs', 'drawMs'].map(field =>
    [field, stats(selected.map(row => row[field]).filter(Number.isFinite))]));
  groups[kind].inputsWithoutDraw = selected.filter(row => row.firstDrawMs === undefined).length;
  groups[kind].updates = {
    inputs: selected.length,
    renders: selected.reduce((sum, row) => sum + (row.renderCount ?? 0), 0),
    draws: selected.reduce((sum, row) => sum + (row.drawCount ?? 0), 0),
    renderCount: stats(selected.map(row => row.renderCount ?? 0)),
  };
}
const samples = JSON.parse(fs.readFileSync(path.join(path.dirname(metadataPath), 'samples.json'), 'utf8'));
const isolated = samples.filter(sample => ['single-key', 'backspace'].includes(sample.operation) && sample.sentTicks)
  .map(sample => {
    const kind = sample.operation === 'single-key' ? 'native-text' : 'key-edit';
    const candidates = rows.filter(row => row.kind === kind && row.keyTicks >= sample.sentTicks && row.startTicks <= sample.observedTicks);
    // Do not silently assign ambiguous matches (e.g. composition or input coalescing).
    if (candidates.length !== 1) return { operation: sample.operation, sample: sample.sample, matches: candidates.length };
    const row = candidates[0];
    const ms = (a, b) => (b - a) * 1000 / stopwatchFrequency;
    return { operation: sample.operation, sample: sample.sample, input: row.input,
      sendToKeyMs: ms(sample.sentTicks, row.keyTicks), keyToInputMs: ms(row.keyTicks, row.startTicks),
      inputToDrawMs: row.firstDrawMs,
      drawToObservedMs: row.drawEndTicks ? ms(row.drawEndTicks, sample.observedTicks) : undefined,
      totalMs: sample.milliseconds };
  });
const isolatedGroups = Object.fromEntries(['single-key', 'backspace'].map(operation => [operation,
  Object.fromEntries(['sendToKeyMs', 'keyToInputMs', 'inputToDrawMs', 'drawToObservedMs', 'totalMs'].map(field =>
    [field, stats(isolated.filter(row => row.operation === operation).map(row => row[field]).filter(Number.isFinite))]))]));
fs.writeFileSync(outputPath, JSON.stringify({ stopwatchFrequency, groups, isolatedGroups, isolated, inputs: rows,
  keyEvents, draws, presents, xamlFrames }, null, 2) + '\n');
console.log(JSON.stringify({ groups, isolatedGroups }, null, 2));
