// Windows integration check against a built Azunote. Uses a fresh WebView2 profile.
import { spawn } from 'node:child_process';
import { mkdtemp, writeFile, readFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import assert from 'node:assert/strict';

const directory = await mkdtemp(join(tmpdir(), 'azunote-monaco-smoke-'));
const file = join(directory, 'sample.md');
const original = '# Monaco\r\n日本語🐱\r\nlast line\r\n';
await writeFile(file, original);
const executable = resolve(fileURLToPath(new URL('../bin/Debug/net10.0-windows10.0.19041.0/win-x64/Azunote.exe', import.meta.url)));
const port = 19000 + Math.floor(Math.random() * 10000);
const app = spawn(executable, [file], {
  windowsHide: true, stdio: 'ignore',
  env: { ...process.env, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: `--remote-debugging-port=${port}`,
    WEBVIEW2_USER_DATA_FOLDER: join(directory, 'webview') },
});
let socket;
let sequence = 0;
const pending = new Map();
const errors = [];
const delay = () => new Promise(r => setTimeout(r, 100));
async function until(check, label) {
  const deadline = Date.now() + 30000;
  while (Date.now() < deadline) {
    if (await check()) return;
    await delay();
  }
  throw new Error(`Timed out: ${label}`);
}
function send(method, params = {}) {
  return new Promise((resolve, reject) => {
    const id = ++sequence;
    pending.set(id, { resolve, reject });
    socket.send(JSON.stringify({ id, method, params }));
  });
}
async function evaluate(expression) {
  const result = await send('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true });
  if (result.exceptionDetails) throw new Error(JSON.stringify(result.exceptionDetails));
  return result.result.value;
}
async function shortcut(key, code, keyCode, modifiers = 2) {
  await send('Input.dispatchKeyEvent', { type: 'keyDown', key, code, windowsVirtualKeyCode: keyCode, modifiers });
  await send('Input.dispatchKeyEvent', { type: 'keyUp', key, code, windowsVirtualKeyCode: keyCode, modifiers });
}
async function connect(url) {
  socket?.close();
  socket = new WebSocket(url);
  await new Promise((resolve, reject) => { socket.onopen = resolve; socket.onerror = reject; });
  socket.onmessage = ({ data }) => {
    const message = JSON.parse(data);
    if (message.method === 'Runtime.exceptionThrown') errors.push(message.params);
    if (message.id && pending.has(message.id)) {
      const { resolve, reject } = pending.get(message.id);
      pending.delete(message.id);
      if (message.error) reject(message.error); else resolve(message.result);
    }
  };
  await send('Runtime.enable');
  await until(() => evaluate('!!document.querySelector(".monaco-editor textarea")'), 'Monaco rendering');
  await evaluate('import("./editor.js").then(m => { window.__editor = m.editor; })');
  await until(() => evaluate('window.__editor.getRawOptions().readOnly === false && window.__editor.getModel().getValue().includes("日本語")'), 'document and settings synchronization');
}
try {
  let page;
  await until(async () => {
    try {
      const pages = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
      page = pages.find(p => p.url === 'https://azunote-monaco.invalid/index.html');
      return !!page;
    } catch { return false; }
  }, 'WebView2 debugger');
  await connect(page.webSocketDebuggerUrl);
  await evaluate(`window.__keys = []; window.__out = []; window.__in = [];
    window.addEventListener('keydown', e => window.__keys.push({key:e.key, code:e.code, ctrl:e.ctrlKey}), true);
    const originalPost = window.chrome.webview.postMessage.bind(window.chrome.webview);
    window.chrome.webview.postMessage = m => { window.__out.push(m); originalPost(m); };
    window.chrome.webview.addEventListener('message', e => window.__in.push(e.data));
    document.querySelector('.monaco-editor textarea').focus();`);
  await evaluate('window.__editor.trigger("smoke", "type", {text: "追記🐾"})');
  await shortcut('s', 'KeyS', 83);
  await until(async () => (await readFile(file, 'utf8')).startsWith('追記🐾'), 'save reaches disk');
  assert.equal(await readFile(file, 'utf8'), '追記🐾' + original);
  console.log('PASS: Japanese/emoji input, Ctrl+S and CRLF preservation');
  await shortcut('z', 'KeyZ', 90);
  await shortcut('s', 'KeyS', 83);
  await until(async () => (await readFile(file, 'utf8')) === original, 'shared document undo');
  console.log('PASS: Ctrl+Z uses document undo');
  await shortcut('y', 'KeyY', 89);
  await shortcut('s', 'KeyS', 83);
  await until(async () => (await readFile(file, 'utf8')) === '追記🐾' + original, 'shared document redo');
  console.log('PASS: Ctrl+Y uses document redo');
  await evaluate('window.__editor.trigger("smoke", "undo", null)');
  await shortcut('s', 'KeyS', 83);
  await until(async () => (await readFile(file, 'utf8')) === original, 'Monaco undo action');
  console.log('PASS: Monaco undo action uses host history');

  await shortcut('\\', 'Backslash', 220);
  let duplicate;
  await until(async () => {
    const pages = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
    duplicate = pages.find(p => p.id !== page.id && p.url === page.url);
    return !!duplicate;
  }, 'duplicate window');
  await connect(duplicate.webSocketDebuggerUrl);
  await evaluate('window.__editor.setPosition({lineNumber:2,column:1}); window.__editor.trigger("smoke", "type", {text:"共有"})');
  await shortcut('s', 'KeyS', 83);
  const shared = original.replace('日本語', '共有日本語');
  await until(async () => (await readFile(file, 'utf8')) === shared, 'duplicate window save');
  await connect(page.webSocketDebuggerUrl);
  assert.equal(await evaluate('window.__editor.getModel().getValue()'), shared.replaceAll('\r\n', '\n'));
  console.log('PASS: duplicate windows synchronize text and saved CRLF positions');
  assert.deepEqual(errors, []);
  console.log('PASS: no JavaScript runtime errors');
} catch (error) {
  if (socket?.readyState === WebSocket.OPEN) {
    console.error(await evaluate('JSON.stringify({keys:window.__keys,out:window.__out,incoming:window.__in,text:document.body.innerText})'));
  }
  console.error(errors);
  throw error;
} finally {
  socket?.close();
  app.kill();
  console.log(`Smoke test files: ${directory}`);
}
