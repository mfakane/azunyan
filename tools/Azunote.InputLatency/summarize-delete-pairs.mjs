import fs from 'node:fs';
import path from 'node:path';

const [prefix, ...cases] = process.argv.slice(2);
if (!prefix || !cases.length) throw new Error('summarize-delete-pairs.mjs outputPrefix label=directory ...');
const rows = [], runs = [];
const fields = ['milliseconds', 'pairMilliseconds', 'insertMilliseconds', 'actualKeyGapMs', 'observedHoldMs'];
function stats(values) {
  const sorted = values.sort((a, b) => a - b);
  return { count: sorted.length, p50: sorted[Math.ceil(sorted.length * .5) - 1],
    p95: sorted[Math.ceil(sorted.length * .95) - 1], max: sorted.at(-1) };
}
for (const [run, entry] of cases.entries()) {
  const separator = entry.indexOf('=');
  if (separator < 1) throw new Error(`Expected label=directory: ${entry}`);
  const variant = entry.slice(0, separator), directory = entry.slice(separator + 1);
  const metadata = JSON.parse(fs.readFileSync(path.join(directory, 'metadata.json'), 'utf8'));
  if (metadata.workload !== 'delete-pairs') throw new Error(`Wrong workload: ${directory}`);
  const samples = JSON.parse(fs.readFileSync(path.join(directory, 'samples.json'), 'utf8'));
  for (const condition of ['visible+0', 'visible+100', 'visible+500', 'send+100']) {
    const selected = samples.filter(row => row.operation === `delete-pair-${condition}`);
    if (selected.length !== metadata.samples || selected.some(row => fields.some(field => !Number.isFinite(row[field]))))
      throw new Error(`Incomplete deletion pairs: ${directory} ${condition}`);
  }
  runs.push({ variant, run, metadata });
  rows.push(...samples.map(sample => ({ variant, run, characters: metadata.characters, ...sample })));
}
const groups = [];
for (const variant of new Set(rows.map(row => row.variant)))
  for (const characters of new Set(rows.map(row => row.characters)))
    for (const operation of new Set(rows.map(row => row.operation))) {
      const selected = rows.filter(row => row.variant === variant && row.characters === characters && row.operation === operation);
      if (selected.length) groups.push({ variant, characters, operation,
        ...Object.fromEntries(fields.map(field => [field, stats(selected.map(row => row[field]))])) });
    }
fs.writeFileSync(`${prefix}.json`, JSON.stringify({ runs, groups }, null, 2) + '\n');
const columns = ['variant', 'run', 'characters', 'operation', 'sample', ...fields,
  'insertSentTicks', 'insertObservedTicks', 'sentTicks', 'observedTicks'];
fs.writeFileSync(`${prefix}-samples.csv`, columns.join(',') + '\n' + rows.map(row => columns.map(column => row[column]).join(',')).join('\n') + '\n');
console.log(JSON.stringify(groups, null, 2));
