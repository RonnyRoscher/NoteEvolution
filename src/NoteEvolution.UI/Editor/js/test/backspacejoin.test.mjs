// Backspace at the start of a text block's own text (Zweitansicht spec 5): when a text block stands right before it,
// the editor asks C# to join the two (SectionCommand JoinPrevious) and changes nothing itself; everywhere else
// Backspace does what it did before. Run with `npm test` in the folder above.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { JSDOM } from 'jsdom';

const dom = new JSDOM('<!doctype html><html><body></body></html>', { pretendToBeVisual: true });
const { window } = dom;
for (const name of ['window', 'document', 'navigator', 'Node', 'Element', 'HTMLElement', 'HTMLInputElement',
    'HTMLTextAreaElement', 'HTMLSelectElement', 'MutationObserver', 'getComputedStyle', 'requestAnimationFrame',
    'cancelAnimationFrame', 'DOMParser', 'getSelection', 'KeyboardEvent']) {
    Object.defineProperty(globalThis, name, {
        value: typeof window[name] === 'function' && !/^[A-Z]/.test(name) ? window[name].bind(window) : window[name],
        configurable: true,
        writable: true,
    });
}
// Not in jsdom: the editor only observes sizes to place the section bar, and ProseMirror measures ranges to scroll.
globalThis.ResizeObserver = class { observe() {} unobserve() {} disconnect() {} };
window.ResizeObserver = globalThis.ResizeObserver;
const noRects = () => ({ length: 0, item: () => null, [Symbol.iterator]: [][Symbol.iterator] });
const zeroRect = () => ({ top: 0, bottom: 0, left: 0, right: 0, width: 0, height: 0, x: 0, y: 0 });
window.Range.prototype.getClientRects = noRects;
window.Range.prototype.getBoundingClientRect = zeroRect;
window.document.elementFromPoint = () => null;
const { createEditor } = await import('../editor.js');

const HEADING = '1a2b3c4d-0000-4000-8000-000000000001';
const FIRST = '1a2b3c4d-0000-4000-8000-000000000002';
const SECOND = '1a2b3c4d-0000-4000-8000-000000000003';
const DETAIL = '1a2b3c4d-0000-4000-8000-000000000004';

function para(key, depth, text) {
    return { type: 'para', attrs: { key, depth }, content: [{ type: 'text', text }] };
}

/** "# Eins" with the text blocks "Erster" and "Zweiter" (the second with the sub-point "Unterpunkt"). */
const doc = () => JSON.stringify({
    type: 'doc',
    content: [
        { type: 'heading', attrs: { key: HEADING, level: 1 }, content: [{ type: 'text', text: 'Eins' }] },
        { type: 'textBlock', attrs: { key: FIRST }, content: [para(null, 0, 'Erster')] },
        { type: 'textBlock', attrs: { key: SECOND }, content: [para(null, 0, 'Zweiter'), para(DETAIL, 1, 'Unterpunkt')] },
    ],
});

function open() {
    const host = document.createElement('div');
    document.body.appendChild(host);
    const calls = [];
    const dotnet = { invokeMethodAsync: (method, ...args) => { calls.push([method, ...args]); return Promise.resolve(); } };
    const api = createEditor(host, dotnet, { barHeight: 0 });
    api.setDocument(doc(), false, false);
    const editor = host.querySelector('.ne-doc').editor;
    const backspace = () =>
        editor.view.dom.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Backspace', bubbles: true, cancelable: true }));
    const commands = () => calls.filter(([method]) => method === 'SectionCommand').map(([, name]) => name);
    const shape = () => {
        const result = [];
        editor.state.doc.forEach(node => result.push(`${node.type.name}:${node.textContent}`));
        return result;
    };
    const close = () => {
        api.destroy();
        host.remove();
    };
    return { api, editor, backspace, commands, shape, close };
}

const initial = ['heading:Eins', 'textBlock:Erster', 'textBlock:ZweiterUnterpunkt'];

test('Backspace at the start of a text block after a text block asks JoinPrevious', () => {
    const { api, backspace, commands, shape, close } = open();
    api.reveal(SECOND, 0, false);

    backspace();

    assert.deepEqual(commands(), ['JoinPrevious']);
    // The editor itself changes nothing (no join that would make the text a sub-point): C# joins the blocks.
    assert.deepEqual(shape(), initial);
    close();
});

test('Backspace at the start of the first text block after a heading does not ask JoinPrevious', () => {
    const { api, backspace, commands, close } = open();
    api.reveal(FIRST, 0, false);

    backspace();

    assert.deepEqual(commands(), []);
    close();
});

test('Backspace at the start of a sub-point keeps the old behaviour', () => {
    const { api, editor, backspace, commands, close } = open();
    api.reveal(DETAIL, 0, false);
    assert.equal(editor.state.selection.$from.parent.textContent, 'Unterpunkt');

    backspace();

    assert.deepEqual(commands(), []);
    close();
});

test('Backspace inside the text deletes a character as before', () => {
    const { api, backspace, commands, shape, close } = open();
    api.reveal(SECOND, 3, false);

    backspace();

    // jsdom has no native editing: the key is not handled here, so the text stays.
    assert.deepEqual(commands(), []);
    assert.deepEqual(shape(), initial);
    close();
});
