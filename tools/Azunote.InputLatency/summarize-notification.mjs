import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';

const root = process.argv[2] ?? 'artifacts/input-notification/final';
const prefix = process.argv[3] ?? 'tools/Azunote.InputLatency/results/2026-11-20-notification';
const percentile = (sorted, fraction) => sorted[Math.ceil(sorted.length * fraction) - 1];
function stats(values) {
  const sorted = [...values].sort((a, b) => a - b);
  return { count: sorted.length, p50: percentile(sorted, .5), p95: percentile(sorted, .95), max: sorted.at(-1) };
}
const rows = [];
const cases = [];
for (const run of [1, 2]) for (const variant of ['control', 'updated']) for (const size of ['10k', '1m']) {
  const name = `final${run}-${variant}-${size}`;
  const directory = path.join(root, name);
  const metadata = JSON.parse(fs.readFileSync(path.join(directory, 'metadata.json'), 'utf8'));
  const samples = JSON.parse(fs.readFileSync(path.join(directory, 'samples.json'), 'utf8'));
  if (metadata.characters !== (size === '10k' ? 10058 : 1000082)) throw new Error(`Wrong workload: ${name}`);
  for (const operation of ['single-key', 'backspace', 'completion-warm']) {
    if (samples.filter(row => row.operation === operation).length !== metadata.samples)
      throw new Error(`Incomplete samples: ${name} ${operation}`);
  }
  for (const operation of ['continuous-20keys-s', 'continuous-100keys-s']) {
    if (samples.filter(row => row.operation === operation).length !== 96)
      throw new Error(`Incomplete burst samples: ${name} ${operation}`);
  }
  cases.push({ name, metadata, captureMs: stats(JSON.parse(fs.readFileSync(path.join(directory, 'capture-times.json'), 'utf8'))) });
  rows.push(...samples.map(sample => ({ variant, characters: metadata.characters, run, ...sample })));
}
const groups = [];
for (const characters of [10058, 1000082]) for (const variant of ['control', 'updated']) {
  const selected = rows.filter(row => row.characters === characters && row.variant === variant);
  for (const operation of [...new Set(selected.map(row => row.operation))])
    groups.push({ characters, variant, operation, ...stats(selected.filter(row => row.operation === operation).map(row => row.milliseconds)) });
}
const builds = JSON.parse(fs.readFileSync(path.join(root, 'builds.json'), 'utf8'));
const provenancePath = path.join(root, 'provenance.json');
const provenance = fs.existsSync(provenancePath)
  ? JSON.parse(fs.readFileSync(provenancePath, 'utf8'))
  : { controlCode: 'Native master 938fc20 with the tracing, completion and Core optimizations at 50b24b7; Monaco shell excluded.',
      updatedCode: 'Control plus early queued native input notification and DocumentStatusPresenter indentation caching.' };
if (!provenance.controlCode || !provenance.updatedCode) throw new Error('Comparison provenance must name both builds.');
const summary = { ...provenance,
  note: 'Two processes per variant/size; reversed variant ordering. Logging disabled; no builds or UI tests ran during final measurements. Same pixel endpoint and nearest-rank percentiles as original comparison. Continuous character samples within each burst are correlated.',
  patchSha256: crypto.createHash('sha256').update(fs.readFileSync(path.join(root, '../changes.patch'))).digest('hex'),
  assemblies: Object.fromEntries(Object.entries(builds).map(([key, value]) => [key, value.assemblies])),
  cases, groups };
fs.writeFileSync(`${prefix}.json`, JSON.stringify(summary, null, 2) + '\n');
const columns = ['variant', 'characters', 'run', 'operation', 'sample', 'milliseconds', 'sentTicks', 'observedTicks', 'actualSendOffsetMs', 'polls'];
fs.writeFileSync(`${prefix}-samples.csv`, columns.join(',') + '\n' + rows.map(row => columns.map(column => row[column] ?? '').join(',')).join('\n') + '\n');
for (const group of groups) console.log(JSON.stringify(group));
