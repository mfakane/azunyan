import { build } from 'esbuild';
import { mkdir, copyFile } from 'node:fs/promises';
await mkdir('dist', { recursive: true });
await build({
  entryPoints: {
    editor: 'editor.js',
    'editor.worker': 'node_modules/monaco-editor/esm/vs/editor/editor.worker.js',
    'json.worker': 'node_modules/monaco-editor/esm/vs/language/json/json.worker.js',
    'css.worker': 'node_modules/monaco-editor/esm/vs/language/css/css.worker.js',
    'html.worker': 'node_modules/monaco-editor/esm/vs/language/html/html.worker.js',
    'ts.worker': 'node_modules/monaco-editor/esm/vs/language/typescript/ts.worker.js',
  },
  bundle: true, outdir: 'dist', format: 'esm', minify: true,
  loader: { '.ttf': 'file' },
});
await copyFile('index.html', 'dist/index.html');
await copyFile('node_modules/monaco-editor/LICENSE', 'dist/MonacoLicense.txt');
await copyFile('node_modules/monaco-editor/ThirdPartyNotices.txt', 'dist/MonacoNotices.txt');
