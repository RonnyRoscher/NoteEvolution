// The report of the top visible element (the breadcrumbs, spec 4) in a DOM (jsdom): the first top-level node whose
// bottom is below the top of the scrolling pane, at most once per frame and only when it changed, and after
// setDocument and reveal. Run with `npm test` in the folder above.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { JSDOM } from 'jsdom';

const dom = new JSDOM('<!doctype html><html><body></body></html>', { pretendToBeVisual: true });
const { window } = dom;
for (const name of ['window', 'document', 'navigator', 'Node', 'Element', 'HTMLElement', 'HTMLInputElement',
    'HTMLTextAreaElement', 'HTMLSelectElement', 'MutationObserver', 'getComputedStyle', 'requestAnimationFrame',
    'cancelAnimationFrame', 'DOMParser', 'getSelection']) {
    Object.defineProperty(globalThis, name, {
        value: typeof window[name] === 'function' && !/^[A-Z]/.test(name) ? window[name].bind(window) : window[name],
        configurable: true,
        writable: true,
    });
}
globalThis.ResizeObserver = class { observe() {} unobserve() {} disconnect() {} };
window.ResizeObserver = globalThis.ResizeObserver;
const noRects = () => ({ length: 0, item: () => null, [Symbol.iterator]: [][Symbol.iterator] });
const zeroRect = () => ({ top: 0, bottom: 0, left: 0, right: 0, width: 0, height: 0, x: 0, y: 0 });
window.Range.prototype.getClientRects = noRects;
window.Range.prototype.getBoundingClientRect = zeroRect;
window.document.elementFromPoint = () => null;
const { createEditor } = await import('../editor.js');

const H = '6650a1c2-1b7e-4c1d-9a0f-2b3c4d5e6f70';
const A = '92c1b3d4-6d3f-4a0c-8e5b-3c4d5e6f7081';
const B = 'a3d2c4e5-7e40-4b1d-9f6c-4d5e6f708192';

const block = (key, text) => ({ type: 'textBlock', attrs: { key }, content: [{ type: 'para', attrs: { key: null }, content: [{ type: 'text', text }] }] });
const heading = (key, text) => ({ type: 'heading', attrs: { key, level: 1 }, content: [{ type: 'text', text }] });
const doc = JSON.stringify({ type: 'doc', content: [heading(H, 'Eins'), block(A, 'Erster Text'), block(B, 'Zweiter Text')] });

const frame = () => new Promise(resolve => setTimeout(resolve, 50));

/**
 * An editor in a scrolling pane showing 100..350 (client coordinates): the top-level node i spans 100 px from
 * 100 + 100 i − scrolled, scrolled being what the test sets. Returns the editor, the scroller, the reports and a setter.
 */
function setUp() {
    const scroller = document.createElement('section');
    scroller.style.overflowY = 'auto';
    const host = document.createElement('div');
    scroller.appendChild(host);
    document.body.appendChild(scroller);
    let scrolled = 0;
    scroller.getBoundingClientRect = () => ({ top: 100, bottom: 350, left: 0, right: 500, width: 500, height: 250, x: 0, y: 100 });
    const original = window.Element.prototype.getBoundingClientRect;
    window.Element.prototype.getBoundingClientRect = function () {
        const nodes = [...host.querySelectorAll('.ne-doc > *')];
        const index = nodes.indexOf(this);
        if (index < 0) {
            return original.call(this);
        }
        const top = 100 + 100 * index - scrolled;
        return { top, bottom: top + 100, left: 0, right: 500, width: 500, height: 100, x: 0, y: top };
    };
    const reports = [];
    const dotnet = {
        invokeMethodAsync: (method, ...args) => {
            if (method === 'TopBlockChanged') {
                reports.push(args[0]);
            }
            return Promise.resolve();
        },
    };
    const api = createEditor(host, dotnet, { barHeight: 0 });
    const tearDown = () => {
        api.destroy();
        scroller.remove();
        window.Element.prototype.getBoundingClientRect = original;
    };
    return { api, scroller, reports, scrollTo: value => { scrolled = value; }, tearDown };
}

test('scrolling reports the top visible element once per change', async () => {
    const { api, scroller, reports, scrollTo, tearDown } = setUp();
    api.setDocument(doc, false, false);
    await frame();
    reports.length = 0;

    // Three scroll events in one frame: one report, of the node whose bottom is now below the pane's top.
    scrollTo(150);
    scroller.dispatchEvent(new window.Event('scroll'));
    scrollTo(170);
    scroller.dispatchEvent(new window.Event('scroll'));
    scrollTo(180);
    scroller.dispatchEvent(new window.Event('scroll'));
    await frame();
    assert.deepEqual(reports, [A]);

    // Still the same top element: nothing new.
    scrollTo(190);
    scroller.dispatchEvent(new window.Event('scroll'));
    await frame();
    assert.deepEqual(reports, [A]);

    // A node whose bottom is exactly the pane's top is not visible any more.
    scrollTo(200);
    scroller.dispatchEvent(new window.Event('scroll'));
    await frame();
    assert.deepEqual(reports, [A, B]);

    scrollTo(0);
    scroller.dispatchEvent(new window.Event('scroll'));
    await frame();
    assert.deepEqual(reports, [A, B, H]);

    tearDown();
});

test('setDocument and reveal report the top element', async () => {
    const { api, reports, scrollTo, tearDown } = setUp();
    api.setDocument(doc, false, false);
    assert.deepEqual(reports, [H]);

    // The same document again (a reload after a save): reported again, the view may show another book's place now.
    api.setDocument(doc, false, true);
    assert.deepEqual(reports, [H, H]);

    // reveal scrolls the element to the top (scrollIntoView, here done by hand) and reports it at once.
    window.Element.prototype.scrollIntoView = function () {
        scrollTo(200);
    };
    api.reveal(B);
    assert.deepEqual(reports, [H, H, B]);
    delete window.Element.prototype.scrollIntoView;

    // Nothing more follows in the next frame.
    await frame();
    assert.deepEqual(reports, [H, H, B]);

    tearDown();
});
