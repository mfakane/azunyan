import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';

const root = process.argv[2] ?? 'artifacts/native-input-trace';
const output = process.argv[3] ?? 'tools/Azunote.InputLatency/results/2026-11-20-optimization.json';
const names = ['animation-control-10k', 'no-animation-10k', 'control-1m', 'optimized-1m', 'optimized-10k'];
const runs = names.map(name => {
  const directory = path.join(root, name);
  const metadata = JSON.parse(fs.readFileSync(path.join(directory, 'metadata.json'), 'utf8'));
  const samples = JSON.parse(fs.readFileSync(path.join(directory, 'samples.json'), 'utf8'));
  const summary = Object.fromEntries([...new Set(samples.map(row => row.operation))].map(operation => {
    const values = samples.filter(row => row.operation === operation).map(row => row.milliseconds).sort((a, b) => a - b);
    return [operation, { count: values.length, p50: values[Math.ceil(values.length * .5) - 1],
      p95: values[Math.ceil(values.length * .95) - 1], max: values.at(-1) }];
  }));
  return { name, metadata, summary, samples };
});
const patchPath = path.join(root, 'native-optimization.patch');
const result = { baseline: '938fc209b99de622809ecc192e8bb7a9ac53624a',
  note: 'Same managed Release setup as original comparison; logging disabled. One process per case; warm completion; nearest-rank percentiles. Final optimized cases include both animation removal and ASCII grapheme fast paths. No-animation case has no Core optimization.',
  optimizedPatchSha256: crypto.createHash('sha256').update(fs.readFileSync(patchPath)).digest('hex'), runs };
fs.writeFileSync(output, JSON.stringify(result, null, 2) + '\n');
for (const run of runs) console.log(run.name, JSON.stringify(run.summary));
