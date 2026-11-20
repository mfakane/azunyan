import fs from 'node:fs';
import path from 'node:path';

const [controlDirectory, updatedDirectory, output] = process.argv.slice(2);
if (!output) throw new Error('Usage: node popup-summary.mjs <control-trace> <updated-trace> <output.json>');
function stats(values) {
  const sorted = values.filter(Number.isFinite).sort((a, b) => a - b);
  return { count: sorted.length, p50: sorted[Math.ceil(sorted.length * .5) - 1] ?? null,
    p95: sorted[Math.ceil(sorted.length * .95) - 1] ?? null };
}
function read(directory) {
  const metadata = JSON.parse(fs.readFileSync(path.join(directory, 'metadata.json'), 'utf8'));
  const samples = JSON.parse(fs.readFileSync(path.join(directory, 'samples.json'), 'utf8'))
    .filter(sample => sample.operation === 'completion-warm');
  if (samples.length !== metadata.samples || !(metadata.stopwatchFrequency > 0))
    throw new Error(`Incomplete trace: ${directory}`);
  const events = fs.readFileSync(path.join(directory, 'trace.log'), 'utf8').split(/\r?\n/)
    .map(line => line.match(/^ticks=(\d+); (.*)$/))
    .filter(Boolean).map(match => ({ ticks: Number(match[1]), text: match[2] }))
    .sort((a, b) => a.ticks - b.ticks);
  if (!events.some(event => event.text.startsWith('swapchain-text-presented ')))
    throw new Error(`No native rendering channel in trace: ${directory}`);
  const rows = samples.map(sample => {
    const selected = events.filter(event => event.ticks >= sample.sentTicks && event.ticks <= sample.observedTicks);
    const requests = selected.filter(event => /^completion-request; .*completion=True$/.test(event.text));
    if (requests.length !== 1) throw new Error(`Ambiguous request: ${directory} sample ${sample.sample}`);
    const request = requests[0];
    const generation = request.text.match(/generation=(\d+)/)[1];
    const apply = selected.find(event => event.text.startsWith(`completion-apply; generation=${generation};`));
    const shown = selected.find(event => event.ticks >= apply?.ticks && event.text.startsWith('completion-shown;'));
    if (!apply || !shown) throw new Error(`Unmatched response: ${directory} sample ${sample.sample}`);
    const ms = (first, last) => (last - first) * 1000 / metadata.stopwatchFrequency;
    const lifecycle = selected.filter(event => event.ticks >= apply.ticks && event.text.startsWith('completion-popup-'));
    const firstRendered = lifecycle.find(event => event.text.startsWith('completion-popup-rendered;'));
    const desktop = sample.desktop?.UpdatedTicks;
    if (desktop !== undefined && (desktop < sample.sentTicks || desktop > sample.observedTicks))
      throw new Error(`Invalid desktop timestamp: ${directory} sample ${sample.sample}`);
    const renders = selected.filter(event => event.text.startsWith('render-finished;'));
    return { sample: sample.sample, sentTicks: sample.sentTicks, observedTicks: sample.observedTicks,
      request, apply, shown, lifecycle,
      nativePresents: selected.filter(event => event.text.startsWith('swapchain-text-presented ')).length,
      renderPreparations: renders.length,
      renderPreparationMs: renders.reduce((total, event) => total + Number(event.text.match(/elapsedMs=([\d.]+)/)[1]), 0),
      requestToReadyMs: ms(request.ticks, Number(apply.text.match(/readyTicks=(\d+)/)[1])),
      showMethodMs: Number(shown.text.match(/showMs=([\d.]+)/)[1]),
      showToRenderedMs: firstRendered ? ms(shown.ticks, firstRendered.ticks) : null,
      renderedToCaptureMs: firstRendered ? ms(firstRendered.ticks, sample.observedTicks) : null,
      showToCaptureMs: ms(shown.ticks, sample.observedTicks),
      showToDesktopUpdateMs: desktop === undefined ? null : ms(shown.ticks, desktop),
      renderedToDesktopUpdateMs: desktop === undefined || !firstRendered ? null : ms(firstRendered.ticks, desktop),
      desktopUpdateToCaptureMs: desktop === undefined ? null : ms(desktop, sample.observedTicks),
      desktopAccumulatedFrames: sample.desktop?.AccumulatedFrames ?? null, totalMs: sample.milliseconds };
  });
  const groups = Object.fromEntries(['nativePresents', 'renderPreparations', 'renderPreparationMs',
    'requestToReadyMs', 'showMethodMs', 'showToRenderedMs', 'renderedToCaptureMs', 'showToCaptureMs',
    'showToDesktopUpdateMs', 'renderedToDesktopUpdateMs', 'desktopUpdateToCaptureMs', 'desktopAccumulatedFrames', 'totalMs']
    .map(key => [key, stats(rows.map(row => row[key]))]));
  return { metadata, rows, groups };
}
const result = {
  note: 'Separate diagnostic runs with logging enabled. Counted events are between SendInput and first containing capture; unrelated UI work may occur in that interval. renderPreparationMs sums RenderViewport duration, including popup work performed inside it. Rendered is a global XAML callback, not proof that this popup was presented. Null lifecycle stages mean no corresponding marker was recorded. Stage medians must not be added.',
  control: read(controlDirectory), updated: read(updatedDirectory)
};
if (result.control.metadata.characters !== result.updated.metadata.characters)
  throw new Error('Control and updated traces use different document sizes.');
fs.writeFileSync(output, JSON.stringify(result, null, 2) + '\n');
console.log(JSON.stringify({ control: result.control.groups, updated: result.updated.groups }, null, 2));
