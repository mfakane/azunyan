import { readFile, readdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';

const root = resolve(process.argv[2]);
const rows = [];
const captures = [];
const metadataRows = [];
const groups = new Map();
const quantile = (values, p) => [...values].sort((a,b) => a-b)[Math.max(0, Math.ceil(values.length*p)-1)];
const directories = (await readdir(root)).filter(n => /^final[12]-(master|monaco)-(10k|1m)$/.test(n));
if (directories.length !== 8) throw new Error(`Expected eight completed cases, found ${directories.length}`);
for (const name of directories) {
  const directory = join(root, name);
  const metadata = JSON.parse(await readFile(join(directory, 'metadata.json')));
  metadataRows.push({name,...metadata});
  const samples = JSON.parse(await readFile(join(directory, 'samples.json')));
  const expectedVariant = name.includes('-monaco-') ? 'monaco' : 'master';
  const expectedCharacters = name.endsWith('-10k') ? 10058 : 1000082;
  if (metadata.variant !== expectedVariant || metadata.characters !== expectedCharacters)
    throw new Error(`Wrong workload metadata: ${name}`);
  for (const operation of ['single-key', 'backspace', 'completion-warm', 'continuous-20keys-s', 'continuous-100keys-s']) {
    const expected = operation.startsWith('continuous-') ? 96 : metadata.samples;
    if (samples.filter(sample => sample.operation === operation).length !== expected)
      throw new Error(`Incomplete samples: ${name} ${operation}`);
  }
  const times = JSON.parse(await readFile(join(directory, 'capture-times.json')));
  captures.push({name, p50:quantile(times,.5),p95:quantile(times,.95),n:times.length});
  for (const sample of samples) {
    const row = {run:name,variant:metadata.variant,characters:metadata.characters,...sample};
    rows.push(row);
    const key = `${metadata.characters}/${metadata.variant}/${sample.operation}`;
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key).push(row);
  }
}
const summary = [...groups].map(([key,samples]) => {
  const [characters,variant,operation] = key.split('/');
  const values = samples.map(s => s.milliseconds);
  return {characters:+characters,variant,operation,n:values.length,p50:quantile(values,.5),p95:quantile(values,.95),max:Math.max(...values)};
}).sort((a,b) => a.characters-b.characters || a.operation.localeCompare(b.operation) || a.variant.localeCompare(b.variant));
const revisions = JSON.parse(await readFile(join(root,'revisions.json')));
let builds;
try {
  builds = JSON.parse(await readFile(join(root, 'builds.json')));
} catch (error) {
  if (error.code !== 'ENOENT') throw error;
}
await writeFile(join(root,'summary.json'), JSON.stringify({revisions,builds,metadata:metadataRows,summary,captures},null,2));
const columns = ['run','variant','characters','operation','sample','milliseconds','sentTicks','observedTicks','actualSendOffsetMs','polls'];
await writeFile(join(root,'samples.csv'), [columns.join(','),...rows.map(r=>columns.map(k=>r[k]??'').join(','))].join('\n')+'\n');
const table = [`| Characters | Operation | ${revisions.nativeLabel ?? 'master'} p50 / p95 | Monaco p50 / p95 |`, '| --- | --- | --- | --- |'];
for (const characters of [...new Set(summary.map(s=>s.characters))]) {
  for (const operation of ['single-key','backspace','continuous-20keys-s','continuous-100keys-s','completion-warm']) {
    const find = variant => summary.find(s=>s.characters===characters && s.variant===variant && s.operation===operation);
    const format = s => `${s.p50.toFixed(1)} / ${s.p95.toFixed(1)} ms`;
    table.push(`| ${characters.toLocaleString('en-US')} | ${operation} | ${format(find('master'))} | ${format(find('monaco'))} |`);
  }
}
await writeFile(join(root,'summary.md'), table.join('\n')+'\n');
console.log(table.join('\n'));
