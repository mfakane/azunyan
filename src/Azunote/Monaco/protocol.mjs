// Monaco reports simultaneous edits against the same old model, in UTF-16 offsets.
export function collapseChanges(changes, oldText) {
  const sorted = [...changes].sort((a, b) => b.rangeOffset - a.rangeOffset);
  const start = Math.min(...sorted.map(c => c.rangeOffset));
  const end = Math.max(...sorted.map(c => c.rangeOffset + c.rangeLength));
  let text = oldText.slice(start, end);
  for (const c of sorted) {
    const offset = c.rangeOffset - start;
    text = text.slice(0, offset) + c.text + text.slice(offset + c.rangeLength);
  }
  const positionAt = offset => {
    const lines = oldText.slice(0, offset).split('\n');
    return { line: lines.length - 1, column: lines.at(-1).length };
  };
  const a = positionAt(start), b = positionAt(end);
  return { startLine: a.line, startColumn: a.column, endLine: b.line, endColumn: b.column, text };
}

export function languageId(id, available) {
  const aliases = { 'plain-text': 'plaintext', 'c-sharp': 'csharp', 'c++': 'cpp', 'shell-script': 'shell', 'configuration': 'ini' };
  const candidate = aliases[id] ?? id;
  return available.includes(candidate) ? candidate : 'plaintext';
}

export function shortcutName(e) {
  // Some Windows accessibility/synthetic input has no physical KeyboardEvent.code.
  const fallback = e.key?.length === 1
    ? (/[a-z]/i.test(e.key) ? `Key${e.key.toUpperCase()}` : ({ '\\': 'Backslash' })[e.key] ?? e.key)
    : e.key;
  return `${e.ctrlKey ? 'Ctrl+' : ''}${e.altKey ? 'Alt+' : ''}${e.shiftKey ? 'Shift+' : ''}${e.code || fallback}`;
}
