import test from 'node:test';
import assert from 'node:assert/strict';
import { collapseChanges, languageId, shortcutName } from './protocol.mjs';

test('typing after Japanese and emoji uses UTF-16 columns', () => {
  assert.deepEqual(collapseChanges([{ rangeOffset: 7, rangeLength: 0, text: '猫' }], '日本\n🐱ab'),
    { startLine: 1, startColumn: 4, endLine: 1, endColumn: 4, text: '猫' });
});

test('multiple carets become one replacement while retaining intervening text', () => {
  assert.deepEqual(collapseChanges([
    { rangeOffset: 0, rangeLength: 3, text: 'cat' },
    { rangeOffset: 8, rangeLength: 3, text: 'cat' },
  ], 'dog\n猫🐱\ndog'),
  { startLine: 0, startColumn: 0, endLine: 2, endColumn: 3, text: 'cat\n猫🐱\ncat' });
});

test('a replacement can join lines and insert new lines', () => {
  assert.deepEqual(collapseChanges([{ rangeOffset: 1, rangeLength: 4, text: 'X\nY' }], 'abc\ndef'),
    { startLine: 0, startColumn: 1, endLine: 1, endColumn: 1, text: 'X\nY' });
});

test('known modes map to Monaco and custom modes remain editable as plain text', () => {
  assert.equal(languageId('plain-text', ['plaintext']), 'plaintext');
  assert.equal(languageId('c-sharp', ['plaintext', 'csharp']), 'csharp');
  assert.equal(languageId('markdown', ['plaintext', 'markdown']), 'markdown');
  assert.equal(languageId('my-custom-mode', ['plaintext', 'markdown']), 'plaintext');
});

test('application shortcuts accept physical and accessibility keyboard input', () => {
  assert.equal(shortcutName({ ctrlKey: true, code: 'KeyS', key: 's' }), 'Ctrl+KeyS');
  assert.equal(shortcutName({ ctrlKey: true, code: '', key: 's' }), 'Ctrl+KeyS');
  assert.equal(shortcutName({ ctrlKey: true, shiftKey: true, code: '', key: 'S' }), 'Ctrl+Shift+KeyS');
  assert.equal(shortcutName({ ctrlKey: true, code: '', key: '\\' }), 'Ctrl+Backslash');
});
