import fs from 'node:fs';
import path from 'node:path';
const [root, destination] = process.argv.slice(2);
if (!root || !destination) throw new Error('capture-summary.mjs input-directory output.json');
const read = file => JSON.parse(fs.readFileSync(file, 'utf8'));
const stats = values => {
  const sorted = [...values].sort((a, b) => a - b);
  if (!sorted.length || sorted.some(x => !Number.isFinite(x))) throw new Error('Invalid statistics');
  const q = p => sorted[Math.ceil(p * sorted.length) - 1];
  return { n: sorted.length, p50: q(.5), p95: q(.95), min: sorted[0], max: sorted.at(-1) };
};
const cases = [];
const csv = ['case,operation,sample,sentTicks,observedTicks,desktopUpdatedTicks,accumulatedFrames,milliseconds'];
for (const round of [1, 2]) for (const variant of ['native', 'monaco']) for (const backend of ['gdi', 'dxgi']) {
  const name = `round${round}-${variant}-${backend}`;
  const directory = path.join(root, name), metadata = read(path.join(directory, 'metadata.json'));
  const samples = read(path.join(directory, 'samples.json'));
  for (const row of samples) csv.push([name, row.operation, row.sample, row.sentTicks, row.observedTicks,
    row.desktop?.UpdatedTicks ?? '', row.desktop?.AccumulatedFrames ?? '', row.milliseconds].join(','));
  if (metadata.variant !== variant || metadata.captureBackend !== backend || metadata.workload !== 'all') throw new Error(`Bad metadata: ${name}`);
  const expected = { 'single-key': metadata.samples, backspace: metadata.samples,
    'continuous-20keys-s': 96, 'continuous-100keys-s': 96, 'completion-first-explicit': 1, 'completion-warm': metadata.samples };
  const operations = {};
  for (const [operation, count] of Object.entries(expected)) {
    const rows = samples.filter(x => x.operation === operation);
    if (rows.length !== count || new Set(rows.map(x => x.sample)).size !== count) throw new Error(`Missing/duplicate samples: ${name}/${operation}`);
    for (const row of rows) {
      const latency = (row.observedTicks - row.sentTicks) * 1000 / metadata.stopwatchFrequency;
      if (latency < 0 || Math.abs(row.milliseconds - latency) > .00001) throw new Error(`Invalid sample clock: ${name}`);
      if (backend === 'dxgi') {
        if (!row.desktop || row.desktop.UpdatedTicks < row.sentTicks || row.desktop.UpdatedTicks > row.observedTicks || row.desktop.AccumulatedFrames < 1)
          throw new Error(`Invalid desktop timestamp: ${name}/${operation}/${row.sample}`);
      } else if (row.desktop !== null) throw new Error(`Unexpected desktop timestamp: ${name}`);
    }
    operations[operation] = { observedMs: stats(rows.map(x => x.milliseconds)) };
    if (backend === 'dxgi') Object.assign(operations[operation], {
      desktopUpdatedMs: stats(rows.map(x => (x.desktop.UpdatedTicks - x.sentTicks) * 1000 / metadata.stopwatchFrequency)),
      updateToObservationMs: stats(rows.map(x => (x.observedTicks - x.desktop.UpdatedTicks) * 1000 / metadata.stopwatchFrequency)),
      accumulatedMoreThanOne: rows.filter(x => x.desktop.AccumulatedFrames > 1).length
    });
  }
  if (samples.length !== Object.values(expected).reduce((a, b) => a + b, 0)) throw new Error(`Unexpected samples: ${name}`);
  cases.push({ name, metadata, operations, captureMs: stats(read(path.join(directory, 'capture-times.json'))) });
}
if (new Set(cases.map(x => x.metadata.characters)).size !== 1) throw new Error('Document size mismatch');
const pooled = [];
for (const variant of ['native', 'monaco']) for (const backend of ['gdi', 'dxgi']) {
  const directories = [1, 2].map(r => path.join(root, `round${r}-${variant}-${backend}`));
  const rows = directories.flatMap(d => read(path.join(d, 'samples.json')));
  const frequency = cases[0].metadata.stopwatchFrequency;
  const operations = {};
  for (const operation of Object.keys(cases[0].operations)) {
    const selected = rows.filter(x => x.operation === operation);
    operations[operation] = { observedMs: stats(selected.map(x => x.milliseconds)) };
    if (backend === 'dxgi') Object.assign(operations[operation], {
      desktopUpdatedMs: stats(selected.map(x => (x.desktop.UpdatedTicks - x.sentTicks) * 1000 / frequency)),
      updateToObservationMs: stats(selected.map(x => (x.observedTicks - x.desktop.UpdatedTicks) * 1000 / frequency)),
      accumulatedMoreThanOne: selected.filter(x => x.desktop.AccumulatedFrames > 1).length
    });
  }
  pooled.push({ variant, backend, operations, captureMs: stats(directories.flatMap(d => read(path.join(d, 'capture-times.json')))) });
}
fs.writeFileSync(destination, JSON.stringify({ builds: read(path.join(root, 'builds.json')), cases, pooled }, null, 2) + '\n');
fs.writeFileSync(destination.replace(/\.json$/, '') + '-samples.csv', csv.join('\n') + '\n');
for (const row of pooled) console.log(row.variant, row.backend, JSON.stringify(row.operations['completion-warm']), 'capture', JSON.stringify(row.captureMs));
