import * as monaco from 'monaco-editor';
import { collapseChanges, languageId, shortcutName } from './protocol.mjs';

globalThis.MonacoEnvironment = {
  getWorker(_, label) {
    const name = ({ json: 'json', css: 'css', scss: 'css', less: 'css', html: 'html', handlebars: 'html', razor: 'html', javascript: 'ts', typescript: 'ts' })[label] ?? 'editor';
    return new Worker(new URL(`${name}.worker.js`, import.meta.url), { type: 'module' });
  },
};
const host = window.chrome.webview;
const editor = monaco.editor.create(document.getElementById('editor'), {
  value: '', language: 'plaintext', automaticLayout: true, readOnly: true,
  fontFamily: 'Consolas', fontSize: 14, minimap: { enabled: false },
  scrollBeyondLastLine: false, accessibilitySupport: 'auto',
});
const model = editor.getModel();
model.setEOL(monaco.editor.EndOfLineSequence.LF);
let revision = 0;
let applying = false;
let oldText = '';
const post = message => host.postMessage(message);
for (const command of ['undo', 'redo']) {
  editor.addAction({ id: command, label: command === 'undo' ? 'Undo' : 'Redo',
    run: () => post({ type: 'command', command }) });
}
function selection() {
  const s = editor.getSelection();
  return { anchorLine: s.selectionStartLineNumber - 1, anchorColumn: s.selectionStartColumn - 1,
    activeLine: s.positionLineNumber - 1, activeColumn: s.positionColumn - 1 };
}
function select(s, reveal = true) {
  const a = { lineNumber: s.anchorLine + 1, column: s.anchorColumn + 1 };
  const b = { lineNumber: s.activeLine + 1, column: s.activeColumn + 1 };
  editor.setSelection(new monaco.Selection(a.lineNumber, a.column, b.lineNumber, b.column));
  if (reveal) editor.revealPositionInCenterIfOutsideViewport(b);
}
model.onDidChangeContent(e => {
  if (applying) return;
  const edit = collapseChanges(e.changes, oldText);
  post({ type: 'edit', revision: revision++, ...edit });
  oldText = model.getValue();
});
editor.onDidChangeCursorSelection(() => {
  if (!applying) post({ type: 'selection', revision, ...selection() });
});
// Route application shortcuts through the same ordered channel as text edits.
const commands = {
  'Ctrl+KeyS': 'save', 'Ctrl+Shift+KeyS': 'saveAs', 'Ctrl+KeyO': 'open',
  'Ctrl+KeyN': 'new', 'Ctrl+KeyW': 'close', 'Ctrl+KeyZ': 'undo',
  'Ctrl+KeyY': 'redo', 'Ctrl+Shift+KeyZ': 'redo', 'Ctrl+KeyF': 'find',
  'Ctrl+KeyH': 'replace', 'Ctrl+KeyG': 'goToLine',
  'Ctrl+Shift+KeyP': 'palette', 'F1': 'palette',
  'F3': 'findNext', 'Shift+F3': 'findPrevious', 'Alt+KeyZ': 'wrap',
  'Ctrl+Backslash': 'duplicateWindow', 'Ctrl+Tab': 'nextWindow',
  'Ctrl+Shift+Tab': 'previousWindow',
};
window.addEventListener('keydown', e => {
  if (e.isComposing) return;
  const key = shortcutName(e);
  if (commands[key]) {
    e.preventDefault(); e.stopImmediatePropagation();
    post({ type: 'command', command: commands[key] });
  }
}, true);
host.addEventListener('message', ({ data: m }) => {
  if (m.type === 'action') {
    editor.focus();
    if (m.action !== 'focus') editor.trigger('azunote', m.action, null);
    return;
  }
  applying = true;
  try {
    if (m.type === 'state') {
      const text = m.text.replace(/\r\n?/g, '\n');
      if (m.conflict && oldText !== text) {
        sessionStorage.setItem('azunote-recovered-text', oldText);
        const notice = document.getElementById('notice');
        notice.hidden = false;
        notice.textContent = '同時に文書が変更されました。入力内容を別のAzunoteウィンドウで開く';
        notice.onclick = () => post({ type: 'recover', text: sessionStorage.getItem('azunote-recovered-text') });
      }
      revision = m.revision;
      // setValue is only used for an initial load or conflict recovery.
      if (model.getValue() !== text) model.setValue(text);
      model.setEOL(monaco.editor.EndOfLineSequence.LF);
      oldText = model.getValue();
      select(m);
    } else if (m.type === 'change') {
      if (m.revision !== revision + 1) {
        post({ type: 'resync' }); return;
      }
      model.applyEdits([{ range: new monaco.Range(m.startLine + 1, m.startColumn + 1, m.endLine + 1, m.endColumn + 1), text: m.text }]);
      revision = m.revision;
      oldText = model.getValue();
      select(m);
    } else if (m.type === 'selection') {
      if (m.revision === revision) select(m);
    } else if (m.type === 'settings') {
      monaco.editor.setTheme(m.theme);
      editor.updateOptions({ fontFamily: m.fontFamily, fontSize: m.fontSize, wordWrap: m.wordWrap ? 'on' : 'off', readOnly: m.readOnly });
      model.updateOptions({ tabSize: m.tabSize, indentSize: m.indentSize ?? m.tabSize, insertSpaces: m.insertSpaces });
      monaco.editor.setModelLanguage(model, languageId(m.language, monaco.languages.getLanguages().map(l => l.id)));
    }
  } finally { applying = false; }
});
editor.focus();
post({ type: 'ready' });
export { editor };
