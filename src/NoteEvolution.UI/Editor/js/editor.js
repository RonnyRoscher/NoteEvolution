// The NoteEvolution editor: TipTap schema, editing commands, the uniqueKeys plugin, chip rendering and event
// forwarding to .NET (TipTapInterop). Everything the book file needs is decided in C#.
import { Editor, Extension, Node } from '@tiptap/core';
import Bold from '@tiptap/extension-bold';
import Dropcursor from '@tiptap/extension-dropcursor';
import HardBreak from '@tiptap/extension-hard-break';
import History from '@tiptap/extension-history';
import { undoDepth } from '@tiptap/pm/history';
import Italic from '@tiptap/extension-italic';
import Text from '@tiptap/extension-text';
import { Mapping } from '@tiptap/pm/transform';
import { EditorState, Plugin, PluginKey, TextSelection } from '@tiptap/pm/state';
import { Decoration, DecorationSet } from '@tiptap/pm/view';

/** A new lower-case UUID; crypto.randomUUID needs a secure context, getRandomValues does not. */
function newKey() {
    if (typeof crypto.randomUUID === 'function') {
        return crypto.randomUUID();
    }
    const b = crypto.getRandomValues(new Uint8Array(16));
    b[6] = (b[6] & 0x0f) | 0x40;
    b[8] = (b[8] & 0x3f) | 0x80;
    const h = Array.from(b, x => x.toString(16).padStart(2, '0')).join('');
    return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}

function parseSources(value) {
    try {
        const sources = JSON.parse(value ?? '[]');
        return Array.isArray(sources) ? sources : [];
    } catch {
        return [];
    }
}

// A key is never taken from parsed or pasted HTML (R31): a pasted copy may come from outside the shown document, and
// its key would make C# move the original block. Moves within the editor keep their keys through the drag slice.
const keyAttribute = {
    default: null,
    parseHTML: () => null,
    renderHTML: attrs => (attrs.key ? { 'data-key': attrs.key } : {}),
};

// The status of a text block or detail (the status:: file value: relevant, bemerkung, formulierung, fertig; null for
// a draft). It comes from the book and is only shown: typing never changes it, and new or pasted content has none.
const statusAttribute = {
    default: null,
    parseHTML: () => null,
    renderHTML: attrs => (attrs.status ? { 'data-status': attrs.status } : {}),
};

// The created/updated dates of a text block as shown at its top right (dates) and as its tooltip (datesTitle). They
// come from the book, are only shown and never go back to C# as something to save; new or pasted blocks have none.
const datesAttribute = {
    default: null,
    rendered: false,
    parseHTML: () => null,
};

// textBlock comes first: it is the default node where the document needs one.
const Doc = Node.create({
    name: 'doc',
    topNode: true,
    content: '(textBlock | heading)+',
});

/**
 * A heading of the manuscript; only its title can be edited here, the structure commands and the outline add, move
 * and remove headings.
 */
const Heading = Node.create({
    name: 'heading',
    content: 'text*',
    marks: '',
    defining: true,
    // Text of a neighbouring block never joins into the title (Backspace, Delete, deleting a selection).
    isolating: true,
    addAttributes() {
        return {
            key: keyAttribute,
            level: {
                default: 1,
                parseHTML: el => Number(el.tagName.slice(1)) || 1,
                renderHTML: () => ({}),
            },
        };
    },
    parseHTML() {
        return [1, 2, 3, 4, 5, 6].map(level => ({ tag: `h${level}[data-ne-heading]` }));
    },
    renderHTML({ node, HTMLAttributes }) {
        const level = Math.min(6, Math.max(1, node.attrs.level));
        return [`h${level}`, { ...HTMLAttributes, 'data-ne-heading': '', class: 'ne-heading' }, 0];
    },
});

/**
 * A paragraph of a text block: the first (depth 0) is the block's own text (its status is the text block's), the
 * others its sub-bullets.
 */
const Para = Node.create({
    name: 'para',
    content: 'inline*',
    addAttributes() {
        return {
            key: keyAttribute,
            // A sub-bullet split off (Enter inside the text) or pasted: the key of the block it came from. C# links a new
            // one to the same sources.
            splitFrom: { default: null, rendered: false, parseHTML: el => el.getAttribute('data-key') },
            depth: {
                default: 0,
                parseHTML: el => Number(el.getAttribute('data-depth')) || 0,
                renderHTML: attrs => ({ 'data-depth': attrs.depth, style: `--depth: ${attrs.depth}` }),
            },
            // #notiz: kept for the book file only; the editor does not change it (the status shows a remark).
            isNote: {
                default: false,
                parseHTML: el => el.getAttribute('data-note') === 'true',
                renderHTML: attrs => (attrs.isNote ? { 'data-note': 'true' } : {}),
            },
            status: statusAttribute,
            // The Markdown the paragraph was loaded with; C# keeps it when the text is unchanged.
            md: { default: null, rendered: false, parseHTML: () => null },
        };
    },
    parseHTML() {
        return [{ tag: 'p' }];
    },
    renderHTML({ HTMLAttributes }) {
        return ['p', { ...HTMLAttributes, class: 'ne-para' }, 0];
    },
});

/**
 * A cross reference ((id)) to a heading or text block of the book (spec 2.3): one non-editable inline unit that shows
 * its label ("→ Titel", "→ Verweis fehlt" with missing) and the target's path as its tooltip. C# writes it back as
 * ((id)); label, title and missing come from the book and are only shown. A click calls options.onClicked(id).
 * A foreign reference (to a block outside the book, no cross reference) is such a node too, so every reference is one
 * position of the text as .NET counts it: it shows its reference text like plain text and a click goes nowhere.
 */
const BlockRef = Node.create({
    name: 'blockRef',
    group: 'inline',
    inline: true,
    atom: true,
    selectable: true,
    addOptions() {
        return { onClicked: () => {} };
    },
    addAttributes() {
        return {
            id: { default: null, parseHTML: el => el.getAttribute('data-ref'), renderHTML: attrs => ({ 'data-ref': attrs.id }) },
            label: { default: '', parseHTML: el => el.textContent, rendered: false },
            title: { default: '', parseHTML: el => el.getAttribute('title') ?? '', rendered: false },
            missing: { default: false, parseHTML: el => el.classList.contains('missing'), rendered: false },
            foreign: { default: false, parseHTML: el => el.classList.contains('foreign'), rendered: false },
        };
    },
    parseHTML() {
        return [{ tag: 'span[data-ref]' }];
    },
    renderHTML({ node, HTMLAttributes }) {
        const attrs = { ...HTMLAttributes, class: refClass(node) };
        if (node.attrs.title) {
            attrs.title = node.attrs.title;
        }
        return ['span', attrs, node.attrs.label];
    },
    // Copied as plain text, a reference is what the book file holds.
    renderText: ({ node }) => `((${node.attrs.id}))`,
    addNodeView() {
        return ({ node }) => {
            const dom = document.createElement('span');
            dom.className = refClass(node);
            dom.contentEditable = 'false';
            dom.setAttribute('data-ref', node.attrs.id ?? '');
            dom.textContent = node.attrs.label;
            if (node.attrs.title) {
                dom.title = node.attrs.title;
            }
            if (!node.attrs.foreign) {
                dom.addEventListener('click', () => this.options.onClicked(node.attrs.id));
            }
            return { dom };
        };
    },
});

/** The CSS classes of a blockRef node: ne-ref, plus missing or foreign. */
function refClass(node) {
    return node.attrs.foreign ? 'ne-ref foreign' : node.attrs.missing ? 'ne-ref missing' : 'ne-ref';
}

// The label, tooltip and missing state of a person or citation: they come from the book and are only shown.
const shownAttributes = {
    label: { default: '', parseHTML: el => el.textContent, rendered: false },
    title: { default: '', parseHTML: el => el.getAttribute('title') ?? '', rendered: false },
    missing: { default: false, parseHTML: el => el.classList.contains('missing'), rendered: false },
};

/** A non-editable superscript unit showing node.attrs.label, with its tooltip, of the given class (plus missing). */
function superscript(node, className, data) {
    const dom = document.createElement('sup');
    dom.className = node.attrs.missing ? `${className} missing` : className;
    dom.contentEditable = 'false';
    for (const [name, value] of Object.entries(data)) {
        dom.setAttribute(name, value ?? '');
    }
    dom.textContent = node.attrs.label;
    if (node.attrs.title) {
        dom.title = node.attrs.title;
    }
    return dom;
}

/**
 * A reference ((id)) to a person of the appendix (appendix spec 3.1): one non-editable inline unit, superscript, that
 * shows the person's abbreviation and as tooltip the name and topics. C# writes it back as ((id)). A click calls
 * options.onClicked(id). A reference whose person is gone is a missing blockRef again (see updateRefs).
 */
const PersonRef = Node.create({
    name: 'personRef',
    group: 'inline',
    inline: true,
    atom: true,
    selectable: true,
    addOptions() {
        return { onClicked: () => {} };
    },
    addAttributes() {
        return {
            id: { default: null, parseHTML: el => el.getAttribute('data-person'), renderHTML: attrs => ({ 'data-person': attrs.id }) },
            ...shownAttributes,
        };
    },
    parseHTML() {
        return [{ tag: 'sup[data-person]' }];
    },
    renderHTML({ node, HTMLAttributes }) {
        const attrs = { ...HTMLAttributes, class: 'ne-person-ref' };
        if (node.attrs.title) {
            attrs.title = node.attrs.title;
        }
        return ['sup', attrs, node.attrs.label];
    },
    renderText: ({ node }) => `((${node.attrs.id}))`,
    addNodeView() {
        return ({ node }) => {
            const dom = superscript(node, 'ne-person-ref', { 'data-person': node.attrs.id });
            dom.addEventListener('click', () => this.options.onClicked(node.attrs.id));
            return { dom };
        };
    },
});

/** The macro of a citation as the book file holds it. */
function citeMacro(id, locator) {
    return `{{quelle ((${id}))${locator ? ` ${locator}` : ''}}}`;
}

/** The label of a citation: "[3]", "[3, S. 12]", or the missing label of a source that is no entry. */
function citeLabel(source, locator) {
    if (source.missing) {
        return source.label;
    }
    return locator ? `[${source.label}, ${locator}]` : `[${source.label}]`;
}

/** The text block or detail key and the offset in its text of the inline node at pos (null outside a paragraph). */
function elementAt(doc, pos) {
    const $pos = doc.resolve(pos);
    if ($pos.depth < 2 || $pos.parent.type.name !== 'para') {
        return null;
    }
    const key = $pos.index(1) === 0 ? $pos.node(1).attrs.key : $pos.parent.attrs.key;
    return key ? { key, offset: $pos.parentOffset } : null;
}

/**
 * A source citation {{quelle ((id)) Fundstelle}} (appendix spec 3.2): one non-editable inline unit, superscript, that
 * shows "[3]" or "[3, S. 12]" ("[–]" while no exported text cites the source, red "Verweis fehlt" without the source)
 * and the full reference as its tooltip. C# writes it back from id and locator. A click calls options.onClicked(id)
 * after options.clickDelay ms, unless a double click follows: that calls options.onEdit(id, key, offset) with the key of
 * its text block or detail and its offset there, to change the locator.
 */
const SourceCite = Node.create({
    name: 'sourceCite',
    group: 'inline',
    inline: true,
    atom: true,
    selectable: true,
    addOptions() {
        return { onClicked: () => {}, onEdit: () => {}, clickDelay: 250 };
    },
    addAttributes() {
        return {
            id: { default: null, parseHTML: el => el.getAttribute('data-cite'), renderHTML: attrs => ({ 'data-cite': attrs.id }) },
            locator: {
                default: null,
                parseHTML: el => el.getAttribute('data-locator') || null,
                renderHTML: attrs => (attrs.locator ? { 'data-locator': attrs.locator } : {}),
            },
            ...shownAttributes,
        };
    },
    parseHTML() {
        return [{ tag: 'sup[data-cite]' }];
    },
    renderHTML({ node, HTMLAttributes }) {
        const attrs = { ...HTMLAttributes, class: 'ne-source-cite' };
        if (node.attrs.title) {
            attrs.title = node.attrs.title;
        }
        return ['sup', attrs, node.attrs.label];
    },
    renderText: ({ node }) => citeMacro(node.attrs.id, node.attrs.locator),
    addNodeView() {
        return ({ node, getPos, editor }) => {
            const dom = superscript(node, 'ne-source-cite', { 'data-cite': node.attrs.id });
            let timer = 0;
            dom.addEventListener('click', () => {
                clearTimeout(timer);
                timer = setTimeout(() => this.options.onClicked(node.attrs.id), this.options.clickDelay);
            });
            dom.addEventListener('dblclick', event => {
                clearTimeout(timer);
                event.preventDefault();
                const at = typeof getPos === 'function' ? elementAt(editor.state.doc, getPos()) : null;
                if (at) {
                    this.options.onEdit(node.attrs.id, at.key, at.offset);
                }
            });
            return { dom, destroy: () => clearTimeout(timer) };
        };
    },
});

// The pictures C# has loaded, by path: path → Promise of { src, error }. A picture is asked for once, however often
// it is shown (every editor, every new document of the same target); a document for a new target (setDocument
// without keepCursor, e.g. another book or vault, which may have its own assets/foto.png) forgets them all.
const imageCache = new Map();

/** Forgets the loaded pictures (a new target, and tests; a picture changed on disk is seen after the next one). */
export function clearImageCache() {
    imageCache.clear();
}

/**
 * The picture of path: the answer of load(path), or { src: null, error } for a failed call (also a synchronous throw).
 * A picture is cached; a failure is dropped again once it has been delivered, so the next request asks C# again.
 * Requests while a call is in flight share it.
 */
function loadImage(path, load) {
    if (!imageCache.has(path)) {
        let call;
        try {
            call = Promise.resolve(load(path));
        } catch (error) {
            call = Promise.reject(error);
        }
        const entry = call.then(
            result => result ?? { src: null, error: path },
            error => ({ src: null, error: String(error?.message ?? error) }));
        imageCache.set(path, entry);
        entry.then(result => {
            if (!result.src && imageCache.get(path) === entry) {
                imageCache.delete(path);
            }
        });
    }
    return imageCache.get(path);
}

/** The image as the book file holds it (Markdown, as C# writes it back). */
function imageMarkdown(attrs) {
    return `![${attrs.alt}](${attrs.path})${attrs.suffix}`;
}

/**
 * An image ![alt](path){suffix} in the text of a text block or detail (Logseq syntax): one non-editable inline unit,
 * a figure with the picture (loaded by options.load(path), a Promise of { src, error }, once per path) and the shown
 * caption below it; where the picture cannot be shown (or is remote, which is never loaded) the text error stands in
 * its place, in .ne-image-missing (the path, if the browser cannot decode the loaded data). C# writes it back from path, alt and suffix. A double click calls
 * options.onEdit(key, offset) with the key of its text block or detail and its offset there, to change the caption.
 */
const ImageNode = Node.create({
    name: 'image',
    group: 'inline',
    inline: true,
    atom: true,
    selectable: true,
    draggable: false,
    addOptions() {
        return { load: () => Promise.resolve({ src: null, error: null }), onEdit: () => {} };
    },
    addAttributes() {
        return {
            path: { default: '', parseHTML: el => el.getAttribute('data-image') ?? '', rendered: false },
            alt: { default: '', parseHTML: el => el.getAttribute('data-alt') ?? '', rendered: false },
            // Shown only: the caption under the picture (C# leaves it empty where alt is just a file name).
            caption: { default: '', parseHTML: el => el.getAttribute('data-caption') ?? '', rendered: false },
            suffix: { default: '', parseHTML: el => el.getAttribute('data-suffix') ?? '', rendered: false },
            // Shown only: whether the path is remote, and the text standing in for a picture that is not loaded.
            remote: { default: false, parseHTML: el => el.hasAttribute('data-remote'), rendered: false },
            error: { default: null, rendered: false, parseHTML: el => el.getAttribute('data-error') },
        };
    },
    parseHTML() {
        return [{ tag: 'span[data-image]' }];
    },
    renderHTML({ node }) {
        const attrs = {
            'data-image': node.attrs.path,
            'data-alt': node.attrs.alt,
            'data-caption': node.attrs.caption,
            'data-suffix': node.attrs.suffix,
        };
        if (node.attrs.remote) {
            attrs['data-remote'] = '';
            if (node.attrs.error != null) {
                attrs['data-error'] = node.attrs.error;
            }
        }
        return ['span', attrs, imageMarkdown(node.attrs)];
    },
    renderText: ({ node }) => imageMarkdown(node.attrs),
    addNodeView() {
        return ({ node, getPos, editor }) => {
            const dom = document.createElement('figure');
            dom.className = 'ne-image';
            dom.contentEditable = 'false';
            const missing = text => {
                const span = document.createElement('span');
                span.className = 'ne-image-missing';
                span.textContent = text ?? '';
                dom.prepend(span);
            };
            let alive = true;
            if (node.attrs.remote) {
                missing(node.attrs.error);
            } else {
                loadImage(node.attrs.path, this.options.load).then(result => {
                    if (!alive) {
                        return;
                    }
                    if (result.src) {
                        const img = document.createElement('img');
                        // Data the browser cannot decode would show a broken-image icon.
                        img.onerror = () => {
                            img.remove();
                            missing(node.attrs.path);
                        };
                        img.src = result.src;
                        img.alt = node.attrs.alt;
                        dom.prepend(img);
                    } else {
                        missing(result.error);
                    }
                });
            }
            if (node.attrs.caption) {
                const caption = document.createElement('figcaption');
                caption.textContent = node.attrs.caption;
                dom.appendChild(caption);
            }
            dom.addEventListener('dblclick', event => {
                event.preventDefault();
                const at = typeof getPos === 'function' ? elementAt(editor.state.doc, getPos()) : null;
                if (at) {
                    this.options.onEdit(at.key, at.offset);
                }
            });
            return {
                dom,
                destroy: () => {
                    alive = false;
                },
            };
        };
    },
});

/**
 * The images in the clipboard of a paste event as [{ file, type }] (an image copied from outside the editor; the
 * Markdown of a copied image is text and is pasted as such).
 */
function clipboardImages(event) {
    return [...(event.clipboardData?.items ?? [])]
        .filter(item => item.kind === 'file' && item.type.startsWith('image/'))
        .map(item => ({ file: item.getAsFile(), type: item.type }))
        .filter(image => image.file);
}

/** The base64 of a file's bytes, without a data: prefix. */
function readBase64(file) {
    return new Promise((resolve, reject) => {
        const reader = new FileReader();
        reader.onload = () => resolve(String(reader.result).replace(/^data:[^,]*,/, ''));
        reader.onerror = () => reject(reader.error);
        reader.readAsDataURL(file);
    });
}

/** The inline atoms that stand for a reference: one unit of the text, deleted whole. */
const referenceNodes = new Set(['blockRef', 'personRef', 'sourceCite']);

/**
 * Backspace right after a reference or Delete right before it removes the reference whole (the browser's own deletion
 * would act on the label's characters).
 */
function deleteReference(state, dispatch, forward) {
    const { selection } = state;
    if (!selection.empty) {
        return false;
    }
    const $pos = selection.$from;
    const node = forward ? $pos.nodeAfter : $pos.nodeBefore;
    if (!node || !referenceNodes.has(node.type.name)) {
        return false;
    }
    if (dispatch) {
        const from = forward ? $pos.pos : $pos.pos - node.nodeSize;
        dispatch(state.tr.delete(from, from + node.nodeSize).scrollIntoView());
    }
    return true;
}

const refPattern = /\(\(([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\)\)/gi;

/**
 * Adds to tr what setRefLabels changes in doc: blockRef nodes whose label, title, missing or foreign differ from labels
 * (a Map of lower-case id → { label, title, missing, foreign }) get the new ones, and a reference typed as text whose id labels has
 * becomes a blockRef node with the text's marks, unless the selection touches its inside (it is converted by a later
 * call then).
 */
function updateRefs(tr, doc, labels, selection) {
    const replacements = [];
    doc.descendants((node, pos) => {
        if (node.type.name === 'personRef' || node.type.name === 'sourceCite') {
            // A person who is gone leaves a missing cross reference (setAppendixLabels shows the others).
            const label = labels.get((node.attrs.id ?? '').toLowerCase());
            if (node.type.name === 'personRef' && label?.missing) {
                tr.setNodeMarkup(pos, doc.type.schema.nodes.blockRef, { id: node.attrs.id, ...label });
            }
            return false;
        }
        if (node.type.name === 'blockRef') {
            const label = labels.get((node.attrs.id ?? '').toLowerCase());
            if (label && (label.label !== node.attrs.label || label.title !== node.attrs.title
                || label.missing !== node.attrs.missing || label.foreign !== node.attrs.foreign)) {
                tr.setNodeMarkup(pos, undefined, { ...node.attrs, ...label });
            }
            return false;
        }
        if (!node.isText) {
            return true;
        }
        for (const match of node.text.matchAll(refPattern)) {
            const id = match[1].toLowerCase();
            const label = labels.get(id);
            const from = pos + match.index;
            const to = from + match[0].length;
            if (label && !(selection.from < to && selection.to > from)) {
                replacements.push({ from, to, attrs: { id, ...label }, marks: node.marks });
            }
        }
        return false;
    });
    // From the back, so the positions found stay valid (setNodeMarkup keeps every size).
    for (const { from, to, attrs, marks } of replacements.reverse()) {
        tr.replaceWith(from, to, doc.type.schema.nodes.blockRef.create(attrs, null, marks));
    }
}

const citePattern = /\{\{quelle \(\(([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\)\)(?: ([^}\r\n]*))?\}\}/gi;

/**
 * Adds to tr what setAppendixLabels changes in doc. people and sources are Maps of lower-case id → { label, title,
 * missing }. A blockRef or personRef whose id people has becomes (or stays) a personRef with that label; a sourceCite
 * takes the label of its source (in brackets with its locator, see citeLabel). A reference or citation typed as text
 * whose id people or sources has becomes such a node with the text's marks, unless the selection touches its inside.
 */
function updateAppendix(tr, doc, people, sources, selection) {
    const schema = doc.type.schema;
    const replacements = [];
    const touched = (from, to) => selection.from < to && selection.to > from;
    doc.descendants((node, pos) => {
        const id = (node.attrs.id ?? '').toLowerCase();
        switch (node.type.name) {
            case 'blockRef':
            case 'personRef': {
                const person = people.get(id);
                if (person && (node.type.name === 'blockRef' || person.label !== node.attrs.label
                    || person.title !== node.attrs.title || person.missing !== node.attrs.missing)) {
                    tr.setNodeMarkup(pos, schema.nodes.personRef, { id: node.attrs.id, ...person });
                }
                return false;
            }
            case 'sourceCite': {
                const source = sources.get(id);
                if (source) {
                    const attrs = { label: citeLabel(source, node.attrs.locator), title: source.title, missing: source.missing };
                    if (attrs.label !== node.attrs.label || attrs.title !== node.attrs.title || attrs.missing !== node.attrs.missing) {
                        tr.setNodeMarkup(pos, undefined, { ...node.attrs, ...attrs });
                    }
                }
                return false;
            }
        }
        if (!node.isText) {
            return true;
        }
        const cites = [];
        for (const match of node.text.matchAll(citePattern)) {
            const from = pos + match.index;
            const to = from + match[0].length;
            cites.push([from, to]);
            const source = sources.get(match[1].toLowerCase());
            if (source && !touched(from, to)) {
                const locator = (match[2] ?? '').trim() || null;
                const attrs = { id: match[1].toLowerCase(), locator, label: citeLabel(source, locator), title: source.title, missing: source.missing };
                replacements.push({ from, to, node: schema.nodes.sourceCite.create(attrs, null, node.marks) });
            }
        }
        for (const match of node.text.matchAll(refPattern)) {
            const from = pos + match.index;
            const to = from + match[0].length;
            const person = people.get(match[1].toLowerCase());
            // The reference inside a citation is part of the citation.
            if (person && !touched(from, to) && !cites.some(([a, b]) => from >= a && to <= b)) {
                replacements.push({ from, to, node: schema.nodes.personRef.create({ id: match[1].toLowerCase(), ...person }, null, node.marks) });
            }
        }
        return false;
    });
    // From the back, so the positions found stay valid (setNodeMarkup keeps every size).
    for (const { from, to, node } of replacements.sort((a, b) => b.from - a.from)) {
        tr.replaceWith(from, to, node);
    }
}

/**
 * The paragraphs of a document by key, as { start, size } of their text and { from, to } of the text block that holds
 * them: a text block's key names its first paragraph.
 */
function paragraphsByKey(doc) {
    const result = new Map();
    doc.forEach((node, offset) => {
        if (node.type.name !== 'textBlock') {
            return;
        }
        node.forEach((para, paraOffset, index) => {
            const key = index === 0 ? node.attrs.key : para.attrs.key;
            if (key && !result.has(key)) {
                result.set(key, { start: offset + 2 + paraOffset, size: para.content.size, block: { from: offset, to: offset + node.nodeSize } });
            }
        });
    });
    return result;
}

/**
 * The glossary marks as inline decorations ne-glossary-mark with their tooltip and data-glossary (the entry key):
 * marks is an array of { key, start, length, title, entryKey }, the offsets in the paragraph's text as the editor shows
 * it (each reference node one position). A mark outside its paragraph, or for a key the document does not hold, is
 * ignored.
 */
function glossaryDecorations(doc, marks) {
    const paragraphs = paragraphsByKey(doc);
    const decorations = [];
    for (const mark of marks) {
        const para = paragraphs.get(mark.key);
        if (!para || mark.length <= 0 || mark.start < 0 || mark.start + mark.length > para.size) {
            continue;
        }
        const from = para.start + mark.start;
        decorations.push(Decoration.inline(from, from + mark.length, {
            class: 'ne-glossary-mark',
            title: mark.title ?? '',
            'data-glossary': mark.entryKey ?? '',
        }));
    }
    return DecorationSet.create(doc, decorations);
}

const glossaryKey = new PluginKey('glossaryMarks');

/**
 * Marks the first occurrence of each glossary term (appendix spec 3.3): options.marks() returns the current list. The
 * decorations are computed anew for a transaction with the glossaryKey meta (new marks) and for every new state; typing
 * moves them along until C# sends the marks of the saved text. Ctrl+click (Cmd on a Mac) on one calls
 * options.onClicked(entryKey).
 */
const GlossaryMarks = Extension.create({
    name: 'glossaryMarks',
    addOptions() {
        return { marks: () => [], onClicked: () => {} };
    },
    addProseMirrorPlugins() {
        const decorate = doc => glossaryDecorations(doc, this.options.marks());
        return [
            new Plugin({
                key: glossaryKey,
                state: {
                    init: (_, state) => decorate(state.doc),
                    apply: (tr, decorations, _old, state) => (tr.getMeta(glossaryKey) ? decorate(state.doc) : decorations.map(tr.mapping, tr.doc)),
                },
                props: {
                    decorations: state => glossaryKey.getState(state),
                    handleDOMEvents: {
                        click: (_view, event) => {
                            const mark = event.ctrlKey || event.metaKey ? event.target?.closest?.('.ne-glossary-mark') : null;
                            if (!mark) {
                                return false;
                            }
                            event.preventDefault();
                            this.options.onClicked(mark.getAttribute('data-glossary'));
                            return true;
                        },
                    },
                },
            }),
        ];
    },
});

/**
 * The repetition marks as inline decorations ne-rep-literal, ne-rep-semantic or ne-rep-current (by kind) with their
 * tooltip; marks is an array of { key, start, length, kind, title }, the offsets as for glossaryDecorations. A text block
 * with a current mark (in its own text or a sub-point) gets ne-rep-current-block as a node decoration. A mark outside
 * its paragraph, or for a key the document does not hold, is ignored.
 */
function repetitionDecorations(doc, marks) {
    const classes = { literal: 'ne-rep-literal', semantic: 'ne-rep-semantic', current: 'ne-rep-current' };
    const paragraphs = paragraphsByKey(doc);
    const decorations = [];
    const currentBlocks = new Map();
    for (const mark of marks) {
        const para = paragraphs.get(mark.key);
        const cls = classes[mark.kind];
        if (!para || !cls || mark.length <= 0 || mark.start < 0 || mark.start + mark.length > para.size) {
            continue;
        }
        const from = para.start + mark.start;
        decorations.push(Decoration.inline(from, from + mark.length, { class: cls, title: mark.title ?? '' }));
        if (mark.kind === 'current') {
            currentBlocks.set(para.block.from, para.block.to);
        }
    }
    for (const [from, to] of currentBlocks) {
        decorations.push(Decoration.node(from, to, { class: 'ne-rep-current-block' }));
    }
    return DecorationSet.create(doc, decorations);
}

const repetitionKey = new PluginKey('repetitionMarks');

/**
 * Underlines repetitions (repetitions tab spec 3): options.marks() returns the current list. As with GlossaryMarks the
 * decorations are computed anew for a transaction with the repetitionKey meta (new marks) and for every new state;
 * typing moves them along until C# sends the marks of the saved text. They are only shown: a hover shows the title.
 */
const RepetitionMarks = Extension.create({
    name: 'repetitionMarks',
    addOptions() {
        return { marks: () => [] };
    },
    addProseMirrorPlugins() {
        const decorate = doc => repetitionDecorations(doc, this.options.marks());
        return [
            new Plugin({
                key: repetitionKey,
                state: {
                    init: (_, state) => decorate(state.doc),
                    apply: (tr, decorations, _old, state) => (tr.getMeta(repetitionKey) ? decorate(state.doc) : decorations.map(tr.mapping, tr.doc)),
                },
                props: {
                    decorations: state => repetitionKey.getState(state),
                },
            }),
        ];
    },
});

/** A text block with its dates at the top right, its source chips below and a handle to drag it. */
class TextBlockView {
    constructor(node, options) {
        this.node = node;
        this.options = options;
        this.dom = document.createElement('div');
        this.dom.className = 'ne-block';
        const handle = document.createElement('div');
        handle.className = 'ne-block-handle';
        handle.contentEditable = 'false';
        this.dates = document.createElement('span');
        this.dates.className = 'ne-block-dates';
        this.dates.contentEditable = 'false';
        this.contentDOM = document.createElement('div');
        this.contentDOM.className = 'ne-block-content';
        this.chips = document.createElement('div');
        this.chips.className = 'ne-chips';
        this.chips.contentEditable = 'false';
        this.dom.append(handle, this.dates, this.contentDOM, this.chips);
        this.render();
    }

    update(node) {
        if (node.type !== this.node.type) {
            return false;
        }
        const sourcesChanged = JSON.stringify(node.attrs.sources) !== JSON.stringify(this.node.attrs.sources);
        this.node = node;
        this.render(sourcesChanged);
        return true;
    }

    render(sourcesChanged = true) {
        const { key, sources, status, dates, datesTitle } = this.node.attrs;
        this.dom.setAttribute('data-key', key ?? '');
        this.dom.toggleAttribute('data-has-sources', (sources ?? []).length > 0);
        if (status) {
            this.dom.setAttribute('data-status', status);
        } else {
            this.dom.removeAttribute('data-status');
        }
        // Every keystroke in the block renders it again: the label is only written when it changed.
        if (this.dates.textContent !== (dates ?? '')) {
            this.dates.textContent = dates ?? '';
        }
        if (this.dates.hidden !== !dates) {
            this.dates.hidden = !dates;
        }
        if (datesTitle && this.dates.title !== datesTitle) {
            this.dates.title = datesTitle;
        } else if (!datesTitle && this.dates.hasAttribute('title')) {
            this.dates.removeAttribute('title');
        }
        if (!sourcesChanged) {
            return;
        }
        this.chips.replaceChildren(...(sources ?? []).map(source => this.chip(source)));
    }

    chip(source) {
        const chip = document.createElement('span');
        chip.className = source.broken ? 'ne-chip broken' : 'ne-chip';
        const label = document.createElement('button');
        label.type = 'button';
        label.className = 'ne-chip-label';
        label.textContent = source.label;
        label.addEventListener('click', () => this.options.onChipClicked(source.id));
        const remove = document.createElement('button');
        remove.type = 'button';
        remove.className = 'ne-chip-remove';
        remove.textContent = '×';
        remove.addEventListener('click', () => this.options.onChipRemoved(this.node.attrs.key, source.id));
        chip.append(label, remove);
        return chip;
    }

    stopEvent(event) {
        return this.chips.contains(event.target);
    }

    ignoreMutation(mutation) {
        return mutation.type !== 'selection' && !this.contentDOM.contains(mutation.target);
    }
}

const TextBlock = Node.create({
    name: 'textBlock',
    content: 'para+',
    draggable: true,
    addOptions() {
        return { onChipClicked: () => {}, onChipRemoved: () => {} };
    },
    addAttributes() {
        return {
            key: keyAttribute,
            // A pasted block becomes a copy split from the block it was copied from: new key and id, same sources.
            splitFrom: { default: null, rendered: false, parseHTML: el => el.getAttribute('data-key') },
            sources: {
                default: [],
                parseHTML: el => parseSources(el.getAttribute('data-sources')),
                renderHTML: attrs => ({ 'data-sources': JSON.stringify(attrs.sources ?? []) }),
            },
            status: statusAttribute,
            dates: datesAttribute,
            datesTitle: datesAttribute,
        };
    },
    parseHTML() {
        return [{ tag: 'div[data-ne-block]' }];
    },
    renderHTML({ HTMLAttributes }) {
        return ['div', { ...HTMLAttributes, 'data-ne-block': '' }, 0];
    },
    addNodeView() {
        return ({ node }) => new TextBlockView(node, this.options);
    },
});

/** An empty text block after the heading at depth 1 of $from, with the cursor in it. */
function insertBlockAfterHeading(tr, $from) {
    const at = $from.after(1);
    const schema = tr.doc.type.schema;
    tr.insert(at, schema.nodes.textBlock.create({ key: newKey() }, schema.nodes.para.create()));
    tr.setSelection(TextSelection.create(tr.doc, at + 2));
    tr.scrollIntoView();
}

/**
 * Enter: a new paragraph in the block (a sub-bullet, at least depth 1, without #notiz and status); at the end of a text
 * block without sub-bullets a new text block after it instead (as Ctrl+Enter there). Split inside a text,
 * the new part gets splitFrom (the sub-bullet, or the text block for its own text); at the start of a sub-bullet an
 * empty one is put before it, so that the text keeps its key and its link.
 */
function newParagraph({ tr, dispatch }) {
    const { $from } = tr.selection;
    if ($from.parent.type.name === 'heading') {
        if (dispatch) {
            insertBlockAfterHeading(tr, $from);
        }
        return true;
    }
    if ($from.parent.type.name !== 'para') {
        return false;
    }
    // At the end of a text block that has no sub-points: a new text block on the same level, as Ctrl+Enter there
    // (Tab makes it a sub-point).
    if (tr.selection.empty && $from.depth === 2 && $from.node(1).childCount === 1
        && $from.parentOffset === $from.parent.content.size) {
        return splitTextBlock({ tr, dispatch });
    }
    if (dispatch) {
        if (!tr.selection.empty) {
            tr.deleteSelection();
        }
        const $pos = tr.selection.$from;
        const para = $pos.parent;
        if (para.type.name !== 'para') {
            return true;
        }
        const attrs = { key: null, splitFrom: null, depth: Math.max(1, para.attrs.depth), isNote: false, status: null, md: null };
        const index = $pos.index(1);
        if ($pos.parentOffset === 0 && para.content.size > 0 && index > 0) {
            tr.insert($pos.before(), para.type.create(attrs));
        } else {
            const inside = $pos.parentOffset > 0 && $pos.parentOffset < para.content.size;
            const splitFrom = !inside ? null : index === 0 ? $pos.node(1).attrs.key : para.attrs.key;
            tr.split($pos.pos, 1, [{ type: para.type, attrs: { ...attrs, splitFrom } }]);
        }
        tr.scrollIntoView();
    }
    return true;
}

/**
 * Ctrl+Enter: splits the text block at the cursor; the new part gets a new key, splitFrom and the sources, but no
 * dates and no status (a draft). At the block's end an empty block without splitFrom follows (at its start one is put
 * before it).
 */
function splitTextBlock({ tr, dispatch }) {
    const { $from } = tr.selection;
    if ($from.parent.type.name === 'heading') {
        if (dispatch) {
            insertBlockAfterHeading(tr, $from);
        }
        return true;
    }
    if ($from.parent.type.name !== 'para') {
        return false;
    }
    if (dispatch) {
        if (!tr.selection.empty) {
            tr.deleteSelection();
        }
        const $pos = tr.selection.$from;
        if ($pos.parent.type.name !== 'para' || $pos.depth !== 2) {
            return true;
        }
        const block = $pos.node(1);
        const atEnd = $pos.parentOffset === $pos.parent.content.size && $pos.index(1) === block.childCount - 1;
        const atStart = $pos.parentOffset === 0 && $pos.index(1) === 0;
        if (atEnd || atStart) {
            const empty = block.type.create({ key: newKey() }, $pos.parent.type.create());
            const at = atEnd ? $pos.after(1) : $pos.before(1);
            tr.insert(at, empty);
            if (atEnd) {
                tr.setSelection(TextSelection.create(tr.doc, at + 2));
            }
        } else {
            tr.split($pos.pos, 2, [
                { type: block.type, attrs: { key: newKey(), splitFrom: block.attrs.key, sources: block.attrs.sources } },
                { type: $pos.parent.type, attrs: { key: null, depth: 0, isNote: false, status: null, md: null } },
            ]);
        }
        tr.scrollIntoView();
    }
    return true;
}

/** Calls change(para, index, previousDepth) for every selected paragraph except a block's first; returns attrs or null. */
function changeSelectedParagraphs(tr, change) {
    const { from, to } = tr.selection;
    tr.doc.nodesBetween(from, to, (node, pos) => {
        if (node.type.name !== 'textBlock') {
            return node.type.name === 'doc';
        }
        let previous = 0;
        node.forEach((para, offset, index) => {
            const start = pos + 1 + offset;
            const selected = start + para.nodeSize > from && start < to + (from === to ? 1 : 0);
            let depth = para.attrs.depth;
            if (selected && index > 0) {
                const attrs = change(para, previous);
                if (attrs) {
                    tr.setNodeMarkup(start, undefined, { ...para.attrs, ...attrs });
                    depth = attrs.depth ?? depth;
                }
            }
            previous = index === 0 ? 0 : depth;
        });
        return false;
    });
}

/** Tab / Shift+Tab: depth ±1, between 1 and the previous paragraph's depth + 1. */
const shiftDepth = delta => ({ tr, dispatch }) => {
    if (dispatch) {
        changeSelectedParagraphs(tr, (para, previous) => {
            const depth = Math.min(Math.max(para.attrs.depth + delta, 1), previous + 1);
            return depth === para.attrs.depth ? null : { depth };
        });
    }
    return true;
};

const inHeading = state => state.selection.$from.parent.type.name === 'heading';

/** The paragraph of a text block the whole selection is in, as [index in the block, paragraph]; null otherwise. */
function selectedParagraph(state) {
    const { $from, $to } = state.selection;
    return $from.parent.type.name === 'para' && $from.depth === 2 && $from.sameParent($to) ? [$from.index(1), $from.parent] : null;
}

/** Tab in a text block's own text (its first paragraph): the block goes into the one before it (Einordnen spec 4). */
const inBlockText = state => selectedParagraph(state)?.[0] === 0;

/**
 * Backspace with an empty selection at the start of a text block's own text (its first paragraph) right after another
 * text block: C# joins the two as „Zusammenfügen“ does (Zweitansicht spec 5).
 */
const atTextStartAfterTextBlock = state => {
    const { selection } = state;
    const { $from } = selection;
    if (!selection.empty || $from.parentOffset !== 0 || selectedParagraph(state)?.[0] !== 0) {
        return false;
    }
    const index = $from.index(0);
    return index > 0 && state.doc.child(index - 1).type.name === 'textBlock';
};

/** Shift+Tab in a sub-point of level 1: it becomes a text block of its own (Einordnen spec 4). */
const inFirstLevel = state => {
    const at = selectedParagraph(state);
    return at !== null && at[0] > 0 && at[1].attrs.depth === 1;
};

/**
 * The editing shortcuts. The structure commands (spec 3), the range steps (Alt+Up / Alt+Down) and toggling a remark
 * (Ctrl+Shift+N) run in C#: their shortcuts call options.onSectionCommand with the SectionCommand member name. Tab
 * and Shift+Tab move sub-points here, but a heading, a text block's own text (IndentText) and a sub-point of level 1
 * leaving its block (OutdentDetail) in C#. Backspace at the start of a heading (RemoveHeading) and at the start of a
 * text block's own text after a text block (JoinPrevious) runs in C# as well.
 */
const Keys = Extension.create({
    name: 'noteEvolutionKeys',
    priority: 1000,
    addOptions() {
        return { onSectionCommand: () => {}, onUndoRequested: () => {} };
    },
    addKeyboardShortcuts() {
        const run = command => () => this.editor.commands.command(command);
        const section = name => () => {
            this.options.onSectionCommand(name);
            return true;
        };
        const inHeadingOr = (name, otherwise) => () => (inHeading(this.editor.state) ? section(name)() : otherwise());
        const when = (applies, name, otherwise) => () => (applies(this.editor.state) ? section(name)() : otherwise());
        return {
            Enter: run(newParagraph),
            'Mod-Enter': run(splitTextBlock),
            'Alt-Enter': section('InsertAfter'),
            'Alt-Shift-Enter': section('InsertChild'),
            Tab: inHeadingOr('Indent', when(inBlockText, 'IndentText', run(shiftDepth(1)))),
            'Shift-Tab': inHeadingOr('Outdent', when(inFirstLevel, 'OutdentDetail', run(shiftDepth(-1)))),
            Backspace: () => {
                const { state, view } = this.editor;
                const { selection } = state;
                if (removeStarsAtCursor(state, view.dispatch, true)) {
                    return true;
                }
                if (selection.empty && selection.$from.parentOffset === 0 && inHeading(state)) {
                    return section('RemoveHeading')();
                }
                // Handled here even when C# refuses the join: ProseMirror's own join would make the text a sub-point.
                if (atTextStartAfterTextBlock(state)) {
                    return section('JoinPrevious')();
                }
                return deleteReference(state, view.dispatch, false);
            },
            Delete: () => removeStarsAtCursor(this.editor.state, this.editor.view.dispatch, false)
                || deleteReference(this.editor.state, this.editor.view.dispatch, true),
            'Mod-Shift-n': section('ToggleRemark'),
            'Mod-Shift-N': section('ToggleRemark'),
            'Alt-ArrowUp': section('RangeUp'),
            'Alt-ArrowDown': section('RangeDown'),
            // Nothing left to undo here (e.g. the document was loaded again after a command): the undo of the header.
            'Mod-z': () => {
                if (undoDepth(this.editor.state) > 0) {
                    return false;
                }
                this.options.onUndoRequested();
                return true;
            },
        };
    },
});

/** The occurrences of keys in a document: [key, position, kind] for headings, text blocks and sub-bullets. */
function keyedNodes(doc) {
    const result = [];
    doc.forEach((node, offset) => {
        result.push([node.attrs.key, offset]);
        if (node.type.name === 'textBlock') {
            node.forEach((para, paraOffset, index) => {
                if (index > 0) {
                    result.push([para.attrs.key, offset + 1 + paraOffset]);
                }
            });
        }
    });
    return result;
}

/**
 * Gives every heading, text block and sub-bullet a unique key: a missing or duplicate key is replaced by a new one
 * (a duplicate text block or sub-bullet also gets splitFrom = the original key); a text block or sub-bullet with a new key is new
 * content and has no status and no dates. Of duplicates, the node where the old document's node went keeps the key.
 * Also keeps the paragraph shape: the first paragraph is the block's text (no key, depth 0, no #notiz, no status),
 * every other one has depth 1 … previous depth + 1.
 */
function normalize(transactions, oldState, newState) {
    const mapping = new Mapping();
    transactions.forEach(t => mapping.appendMapping(t.mapping));
    const owner = new Map();
    for (const [key, pos] of keyedNodes(oldState.doc)) {
        if (key) {
            owner.set(key, mapping.map(pos, 1));
        }
    }
    // Each key stays at one place: where its old node went, else at its first occurrence.
    const keeper = new Map();
    for (const [key, pos] of keyedNodes(newState.doc)) {
        if (key && (!keeper.has(key) || owner.get(key) === pos)) {
            keeper.set(key, pos);
        }
    }
    const take = (key, pos) => (key && keeper.get(key) === pos ? key : newKey());
    const tr = newState.tr;
    newState.doc.forEach((node, offset) => {
        const key = take(node.attrs.key, offset);
        if (key !== node.attrs.key) {
            const splitFrom = node.type.name === 'textBlock' && node.attrs.key ? node.attrs.key : node.attrs.splitFrom;
            tr.setNodeMarkup(offset, undefined, node.type.name === 'textBlock'
                ? { ...node.attrs, key, splitFrom, status: null, dates: null, datesTitle: null }
                : { ...node.attrs, key });
        }
        if (node.type.name !== 'textBlock') {
            return;
        }
        let previous = 0;
        node.forEach((para, paraOffset, index) => {
            const pos = offset + 1 + paraOffset;
            const paraKey = index === 0 ? null : take(para.attrs.key, pos);
            const attrs = index === 0
                ? { ...para.attrs, key: paraKey, depth: 0, isNote: false, status: null }
                : {
                    ...para.attrs,
                    key: paraKey,
                    splitFrom: paraKey !== para.attrs.key && para.attrs.key ? para.attrs.key : para.attrs.splitFrom,
                    depth: Math.min(Math.max(para.attrs.depth, 1), previous + 1),
                    status: paraKey === para.attrs.key ? para.attrs.status : null,
                };
            previous = attrs.depth;
            if (attrs.key !== para.attrs.key || attrs.depth !== para.attrs.depth || attrs.isNote !== para.attrs.isNote
                || attrs.status !== para.attrs.status || attrs.splitFrom !== para.attrs.splitFrom) {
                tr.setNodeMarkup(pos, undefined, attrs);
            }
        });
    });
    return tr.docChanged ? tr : null;
}

const UniqueKeys = Extension.create({
    name: 'uniqueKeys',
    addProseMirrorPlugins() {
        return [
            new Plugin({
                key: new PluginKey('uniqueKeys'),
                appendTransaction: (transactions, oldState, newState) =>
                    transactions.some(t => t.docChanged) ? normalize(transactions, oldState, newState) : null,
            }),
        ];
    },
});

function headingList(doc) {
    const list = [];
    doc.forEach(node => {
        if (node.type.name === 'heading') {
            list.push(`${node.attrs.key}:${node.attrs.level}`);
        }
    });
    return list.join('|');
}

/**
 * Headings can be renamed here (an empty title is allowed), but not added, removed or moved by typing: the structure
 * commands and the outline do that.
 */
const FixedHeadings = Extension.create({
    name: 'fixedHeadings',
    addProseMirrorPlugins() {
        return [
            new Plugin({
                key: new PluginKey('fixedHeadings'),
                filterTransaction: (tr, state) => !tr.docChanged || headingList(tr.doc) === headingList(state.doc),
            }),
        ];
    },
});

/**
 * The element at the selection (spec 2): { kind, key, textBlockKey, offset }, or null outside every element. kind is
 * 'heading', 'textBlock' (the block's own text, depth 0) or 'detail' (a paragraph of depth >= 1).
 */
function currentElement(state) {
    const { selection } = state;
    const { $from } = selection;
    let top;
    if ($from.depth >= 1) {
        top = $from.node(1);
    } else if (selection.node) {
        // A dragged block (a node selection of a top-level node).
        top = selection.node;
    } else {
        return null;
    }
    const offset = $from.parent.isTextblock ? $from.parentOffset : 0;
    if (top.type.name === 'heading') {
        return { kind: 'heading', key: top.attrs.key, textBlockKey: null, offset };
    }
    const para = $from.depth >= 2 ? $from.node(2) : null;
    if (!para || para.attrs.depth < 1) {
        return { kind: 'textBlock', key: top.attrs.key, textBlockKey: top.attrs.key, offset };
    }
    return { kind: 'detail', key: para.attrs.key, textBlockKey: top.attrs.key, offset };
}

/**
 * The nodes to decorate for the marked list (a Map key → ownTextOnly), as [position, node, depth] in document order:
 * a heading or a whole text block (depth null); for ownTextOnly on a text block only its first paragraph (depth 0); a
 * detail with the deeper paragraphs that follow it, or with ownTextOnly only its own paragraph (depth: the detail's,
 * where its box starts). Keys the document does not hold are ignored.
 */
function markedNodes(doc, marked) {
    const result = [];
    if (marked.size === 0) {
        return result;
    }
    doc.forEach((node, offset) => {
        const ownTextOnly = marked.get(node.attrs.key);
        if (node.type.name !== 'textBlock' || ownTextOnly === false) {
            if (ownTextOnly !== undefined) {
                result.push([offset, node, null]);
            }
            return;
        }
        // The depth of the marked detail whose deeper paragraphs follow, while they do.
        let detailDepth = null;
        node.forEach((para, paraOffset, index) => {
            const pos = offset + 1 + paraOffset;
            if (index === 0) {
                if (ownTextOnly === true) {
                    result.push([pos, para, 0]);
                }
                return;
            }
            if (detailDepth !== null && para.attrs.depth > detailDepth) {
                result.push([pos, para, detailDepth]);
                return;
            }
            detailDepth = null;
            const paraOwnTextOnly = marked.get(para.attrs.key);
            if (paraOwnTextOnly !== undefined) {
                result.push([pos, para, para.attrs.depth]);
                detailDepth = paraOwnTextOnly ? null : para.attrs.depth;
            }
        });
    });
    return result;
}

/**
 * The decorations of the marked nodes: ne-current on each; nodes that follow each other directly form one segment,
 * drawn as one box by ne-current-first / -last on its ends. A paragraph gets its box's depth as --current-depth.
 */
function markedDecorations(doc, marked) {
    const nodes = markedNodes(doc, marked);
    return DecorationSet.create(doc, nodes.map(([pos, node, depth], i) => {
        const classes = ['ne-current'];
        if (i === 0 || nodes[i - 1][0] + nodes[i - 1][1].nodeSize !== pos) {
            classes.push('ne-current-first');
        }
        if (i === nodes.length - 1 || pos + node.nodeSize !== nodes[i + 1][0]) {
            classes.push('ne-current-last');
        }
        const attrs = { class: classes.join(' ') };
        if (depth !== null) {
            attrs.style = `--current-depth: ${depth}`;
        }
        return Decoration.node(pos, pos + node.nodeSize, attrs);
    }));
}

const markedKey = new PluginKey('markedNodes');

// ---- The Markdown stars of bold and italic ----
// In the paragraph with the cursor, bold text stands between ** and italic text between * (both: ***), as the file has
// it. The stars are widgets, no text of the document: nothing about saving or offsets changes. Backspace right after the
// opening stars, or Delete right before the closing ones, removes that formatting (italic before bold where both start
// or end there). Only while the editor has the focus.

const starsKey = new PluginKey('markdownStars');

/** The star marks in the order they open (the closing order is the reverse): [mark name, stars]. */
const starMarks = [['bold', '**'], ['italic', '*']];

const hasMark = (node, name) => !!node && node.marks.some(mark => mark.type.name === name);

/** The paragraph the cursor is in ({ node, start: position of its content }), or null in a heading or a node selection. */
function cursorPara(state) {
    const { $from } = state.selection;
    return $from.parent.type.name === 'para' ? { node: $from.parent, start: $from.start() } : null;
}

function starWidget(pos, stars, opening) {
    const dom = document.createElement('span');
    dom.className = 'ne-md-star';
    dom.textContent = stars;
    // Opening stars stand before the cursor at their position, closing ones after it.
    return Decoration.widget(pos, dom, { side: opening ? -1 : 1, marks: [], ignoreSelection: true, key: `${opening ? 'o' : 'c'}${stars}` });
}

/** The stars of the paragraph with the cursor; none without the focus. */
function starDecorations(state, focused) {
    const para = focused ? cursorPara(state) : null;
    if (!para) {
        return DecorationSet.empty;
    }
    const decorations = [];
    let previous = null;
    let pos = para.start;
    const boundary = (before, after) => {
        // Closing stars of what ends here (innermost first), then opening stars of what starts here (outermost first).
        const closing = [...starMarks].reverse().filter(([name]) => hasMark(before, name) && !hasMark(after, name));
        const opening = starMarks.filter(([name]) => !hasMark(before, name) && hasMark(after, name));
        if (closing.length > 0) {
            decorations.push(starWidget(pos, closing.map(([, stars]) => stars).join(''), false));
        }
        if (opening.length > 0) {
            decorations.push(starWidget(pos, opening.map(([, stars]) => stars).join(''), true));
        }
    };
    para.node.forEach(child => {
        boundary(previous, child);
        previous = child;
        pos += child.nodeSize;
    });
    boundary(previous, null);
    return DecorationSet.create(state.doc, decorations);
}

/**
 * Backspace (atStart) with the cursor right after opening stars, or Delete with it right before closing ones: removes
 * that formatting from the whole run it stands at; italic first where both start or end there. False anywhere else.
 */
function removeStarsAtCursor(state, dispatch, atStart) {
    const { selection } = state;
    const para = selection.empty ? cursorPara(state) : null;
    if (!para) {
        return false;
    }
    const { $from } = selection;
    const [inside, outside] = atStart ? [$from.nodeAfter, $from.nodeBefore] : [$from.nodeBefore, $from.nodeAfter];
    const found = [...starMarks].reverse().find(([name]) => hasMark(inside, name) && !hasMark(outside, name));
    if (!found) {
        return false;
    }
    const [name] = found;
    // The run of the mark: from the cursor to where the mark ends (or began).
    let from = $from.pos;
    let to = $from.pos;
    let pos = para.start;
    let open = false;
    para.node.forEach(child => {
        const end = pos + child.nodeSize;
        if (atStart && pos >= $from.pos && (open || pos === $from.pos)) {
            open = hasMark(child, name) && (open || pos === $from.pos);
            if (open) {
                to = end;
            }
        }
        pos = end;
    });
    if (!atStart) {
        // Backwards from the cursor.
        const children = [];
        let at = para.start;
        para.node.forEach(child => {
            children.push([at, child]);
            at += child.nodeSize;
        });
        for (let i = children.length - 1; i >= 0; i--) {
            const [start, child] = children[i];
            if (start + child.nodeSize > $from.pos) {
                continue;
            }
            if (!hasMark(child, name)) {
                break;
            }
            from = start;
        }
    }
    if (from === to) {
        return false;
    }
    if (dispatch) {
        dispatch(state.tr.removeMark(from, to, state.schema.marks[name]).scrollIntoView());
    }
    return true;
}

const MarkdownStars = Extension.create({
    name: 'markdownStars',
    addProseMirrorPlugins() {
        const focus = focused => view => {
            view.dispatch(view.state.tr.setMeta(starsKey, { focused }).setMeta('addToHistory', false));
            return false;
        };
        return [
            new Plugin({
                key: starsKey,
                state: {
                    init: () => ({ focused: false, decorations: DecorationSet.empty }),
                    apply: (tr, value, _old, state) => {
                        const focused = tr.getMeta(starsKey)?.focused ?? value.focused;
                        return tr.docChanged || tr.selectionSet || focused !== value.focused
                            ? { focused, decorations: starDecorations(state, focused) }
                            : value;
                    },
                },
                props: {
                    decorations: state => starsKey.getState(state).decorations,
                    handleDOMEvents: { focus: focus(true), blur: focus(false) },
                },
            }),
        ];
    },
});

/**
 * Marks the nodes of the range the app gives (spec 2, "Inhalt des Bereichs"): options.marked() returns the current
 * list (a Map key → ownTextOnly). The decorations are computed anew when the document changes, when a transaction
 * carries the markedKey meta (a new list) and for every new state (setDocument).
 */
const MarkedNodes = Extension.create({
    name: 'markedNodes',
    addOptions() {
        return { marked: () => new Map() };
    },
    addProseMirrorPlugins() {
        const decorate = doc => markedDecorations(doc, this.options.marked());
        return [
            new Plugin({
                key: markedKey,
                state: {
                    init: (_, state) => decorate(state.doc),
                    apply: (tr, decorations, _old, state) => (tr.docChanged || tr.getMeta(markedKey) ? decorate(state.doc) : decorations),
                },
                props: {
                    decorations: state => markedKey.getState(state),
                },
            }),
        ];
    },
});

// Marks the transactions of setBlockDates, setRepetitionMarks and setRefLabels: they only show what the book holds and are not reported
// as an edit.
const shownOnlyKey = 'neShownOnly';

/** The nearest scrolling ancestor of element (the document's scroller if none). */
function scrollParent(element) {
    for (let e = element.parentElement; e; e = e.parentElement) {
        if (/(auto|scroll)/.test(getComputedStyle(e).overflowY)) {
            return e;
        }
    }
    return document.scrollingElement ?? document.documentElement;
}

/** The part of the window that scroller shows, as { top, bottom } in client coordinates. */
function visibleArea(scroller) {
    if (scroller === document.scrollingElement || scroller === document.documentElement) {
        return { top: 0, bottom: window.innerHeight };
    }
    const rect = scroller.getBoundingClientRect();
    return { top: Math.max(rect.top, 0), bottom: Math.min(rect.bottom, window.innerHeight) };
}

/** The views of the editors shown now (two in the split view): a drop asks the others whether a block comes from them. */
const editorViews = new Set();

/**
 * How fast a pane showing top..bottom (client coordinates) scrolls while something is dragged with the pointer at y,
 * in px per second: negative (up) in the top zone, positive (down) in the bottom zone, faster towards the edge
 * (min at the zone's inner end, max at the edge), 0 elsewhere. A zone is at most a third of the pane.
 */
export function dragScrollSpeed(y, top, bottom, zone = 60, min = 240, max = 1200) {
    if (y < top || y > bottom) {
        return 0;
    }
    const size = Math.min(zone, (bottom - top) / 3);
    const speed = distance => (distance < size ? min + (max - min) * (1 - distance / size) : 0);
    return speed(bottom - y) - speed(y - top);
}

/** The scrolling of a pane (editor or outline) during a drag: { scroller, speed, at (time of the last dragover), frame }. */
let dragScroll = null;
let dragHelpersInstalled = false;

function stopDragScroll() {
    dragScroll = null;
}

/** Scrolls the pane under the dragging pointer frame by frame; ends when the drag events stop coming (a resting pointer raises one every 350 ms or so; 1 s without one is the end). */
function dragScrollFrame() {
    // The same clock as the dragover's time (a frame's own timestamp may have another origin).
    const now = performance.now();
    const state = dragScroll;
    if (!state || state.speed === 0 || now - state.at > 1000 || !state.scroller.isConnected) {
        dragScroll = null;
        return;
    }
    // The first frame only takes the time; a long frame counts as 50 ms at most.
    const elapsed = state.frame === undefined ? 0 : Math.min(now - state.frame, 50);
    state.frame = now;
    state.scroller.scrollTop += state.speed * elapsed / 1000;
    requestAnimationFrame(dragScrollFrame);
}

/**
 * A dragover anywhere: the pane under the pointer (an editor's pane, or the tree of an outline, .ne-outline-scroll)
 * scrolls while the pointer is in its top or bottom zone.
 */
function dragScrollOver(event) {
    let found = null;
    const scrollers = [...editorViews].filter(view => view.dom.isConnected).map(view => scrollParent(view.dom));
    scrollers.push(...document.querySelectorAll('.ne-outline-scroll'));
    for (const scroller of scrollers) {
        const whole = scroller === document.scrollingElement || scroller === document.documentElement;
        const rect = whole ? null : scroller.getBoundingClientRect();
        if (rect && (event.clientX < rect.left || event.clientX > rect.right)) {
            continue;
        }
        const area = visibleArea(scroller);
        const speed = dragScrollSpeed(event.clientY, area.top, area.bottom);
        if (speed !== 0) {
            found = { scroller, speed };
            break;
        }
    }
    if (!found) {
        dragScroll = null;
        return;
    }
    const running = dragScroll !== null;
    const same = running && dragScroll.scroller === found.scroller;
    dragScroll = { ...found, at: performance.now(), frame: same ? dragScroll.frame : undefined };
    if (!running) {
        requestAnimationFrame(dragScrollFrame);
    }
}

/**
 * Once for the page: while anything is dragged, the document element has the class ne-dragging (the section bar then
 * lets the pointer through, so a drop lands on the text below it) and the editor panes scroll at their edges. The
 * class is set after the drag started (changing the source while dragstart runs can cancel the drag) and leaves with
 * dragend, a drop, or the next mouse move without a button (a drag whose source was removed raises no dragend).
 */
function installDragHelpers() {
    if (dragHelpersInstalled) {
        return;
    }
    dragHelpersInstalled = true;
    const root = document.documentElement;
    let pending = 0;
    const end = () => {
        clearTimeout(pending);
        pending = 0;
        root.classList.remove('ne-dragging');
        stopDragScroll();
    };
    document.addEventListener('dragstart', () => {
        clearTimeout(pending);
        pending = setTimeout(() => root.classList.add('ne-dragging'));
    }, true);
    document.addEventListener('dragover', dragScrollOver, true);
    document.addEventListener('dragend', end, true);
    document.addEventListener('drop', end, true);
    document.addEventListener('mousemove', event => {
        if (event.buttons === 0 && (pending || root.classList.contains('ne-dragging'))) {
            end();
        }
    }, true);
}

/**
 * The keys of the whole text blocks a drag carries (a slice of complete text blocks, as dragging blocks by their bar
 * gives), or null for anything else (text inside a block, a heading).
 */
function draggedBlockKeys(dragging) {
    const slice = dragging?.slice;
    if (!slice || slice.openStart !== 0 || slice.openEnd !== 0 || slice.content.childCount === 0) {
        return null;
    }
    const keys = [];
    slice.content.forEach(node => keys.push(node.type.name === 'textBlock' && node.attrs.key ? node.attrs.key : null));
    return keys.every(key => key) ? keys : null;
}

/**
 * The key of the text block or heading after which a note dropped at the event's position goes, or null for the
 * start of the view.
 */
function dropTarget(view, event) {
    const doc = view.state.doc;
    let index = -1;
    doc.forEach((node, offset, i) => {
        const dom = view.nodeDOM(offset);
        if (dom && dom.getBoundingClientRect) {
            const rect = dom.getBoundingClientRect();
            if (event.clientY >= rect.top + rect.height / 2) {
                index = i;
            }
        }
    });
    return index >= 0 ? doc.child(index).attrs.key : null;
}

/** Whether the top of the node at pos is at or above the event's position. */
function startsAbove(view, pos, event) {
    const dom = view.nodeDOM(pos);
    return Boolean(dom && dom.getBoundingClientRect && event.clientY >= dom.getBoundingClientRect().top);
}

/**
 * The key of the innermost element under the event's position, where a marked range dragged by its grip lands: a
 * sub-point (a paragraph of depth > 0, it has its own key), else the text block (its own text) or the heading; null
 * above the first element. The element is the last one whose top is at or above the pointer, so a gap belongs to the
 * element above it.
 */
function dropElement(view, event) {
    const doc = view.state.doc;
    let found = null;
    doc.forEach((node, offset) => {
        if (startsAbove(view, offset, event)) {
            found = { node, offset };
        }
    });
    if (!found) {
        return null;
    }
    const { node, offset } = found;
    let key = node.attrs.key;
    if (node.type.name === 'textBlock') {
        node.forEach((para, paraOffset) => {
            if (startsAbove(view, offset + 1 + paraOffset, event)) {
                key = para.attrs.depth > 0 && para.attrs.key ? para.attrs.key : node.attrs.key;
            }
        });
    }
    return key ?? null;
}

/**
 * Creates the editor in host. dotnet receives DocumentChanged(json), CursorChanged(kind, key, textBlockKey, offset),
 * EditorFocused() (whenever the editor gets the focus, before the cursor report that may follow), SectionCommand(name), SectionBoxMoved(barTop, visible), ChipClicked(noteId), ChipRemoved(blockKey, noteId),
 * ReferenceClicked(id), NoteDropped(afterKey, elementKey) (a drop from outside the editors: a note card or the marked range, see dropTarget and dropElement), BlocksDragStarted(keysJson), BlocksDragEnded(), BlocksDropped(keysJson, afterKey) (text blocks dragged from the other editor), UndoRequested() (Ctrl+Z with nothing to undo in the editor), PersonClicked(id), SourceClicked(id), CitationEdit(id, key, offset),
 * LoadImage(path) (returns a Promise of { src, error }: a data URL of the picture, or the text to show instead),
 * ImageEdit(key, offset) (a double click on an image, key and offset of the image's text as CitationEdit has them), ImagePasted(base64, mime) (an image in the clipboard; the paste changes nothing in the document) and
 * GlossaryClicked(entryKey), Typing() (the user typed; at most once per options.typingInterval ms, default 1000),
 * TopBlockChanged(key) (the key of the top visible heading or text block, null for none; when it changed, at most once
 * per frame while scrolling, and after setDocument, also unchanged, and reveal).
 * DocumentChanged is sent lazily: options.changeDelay ms (default 400) after the last change, or at once with 0; C# takes an
 * unsent change before it saves with takePendingDocument(). options.citeClickDelay is how long a click on a citation waits for a double click (ms). options.barHeight is the height of the section bar C# shows at the marking box's bottom
 * (.ne-section-bar in the .ne-editor-pane) until the bar can be measured; the bar may wrap into more lines, so its
 * actual height is followed (the gap below the marking, --bar-height, and the scroll distance from the bottom).
 */
export function createEditor(host, dotnet, options = {}) {
    // The section bar's height: options.barHeight until the bar was first measured, then its last measured height.
    let barHeight = options.barHeight ?? 0;
    // The bar element whose size is observed (Blazor may render a new one, e.g. for another book).
    let observedBar = null;
    const root = document.createElement('div');
    root.className = 'ne-editor-root mode-manuscript';
    root.style.setProperty('--bar-height', `${barHeight}px`);
    host.appendChild(root);
    const call = (method, ...args) => dotnet.invokeMethodAsync(method, ...args).catch(error => console.error(error));
    let lastCursor;
    let lastBox;
    let boxFrame = 0;
    // The marked nodes set by setMarked (key → ownTextOnly); kept for every later document.
    let marked = new Map();
    // The glossary marks set by setAppendixLabels; kept for every later document.
    let glossaryMarks = [];
    // The repetition marks set by setRepetitionMarks; kept for every later document.
    let repetitionMarks = [];

    /**
     * Where the element with the key is in the document (null: the start of the book): its node position, the position
     * its text starts at and the size of that text; null if the document has no such element.
     */
    const findTarget = key => {
        const doc = editor.state.doc;
        let target = key ? null : { pos: 0, at: TextSelection.atStart(doc).from, size: 0 };
        doc.forEach((node, offset) => {
            if (target) {
                return;
            }
            if (node.attrs.key === key) {
                // A heading's title starts inside it, a text block's text inside its first paragraph.
                const heading = node.type.name === 'heading';
                target = { pos: offset, at: offset + (heading ? 1 : 2), size: (heading ? node : node.firstChild).content.size };
            } else if (node.type.name === 'textBlock') {
                node.forEach((para, paraOffset, index) => {
                    if (!target && index > 0 && para.attrs.key === key) {
                        target = { pos: offset + 1 + paraOffset, at: offset + 2 + paraOffset, size: para.content.size };
                    }
                });
            }
        });
        return target;
    };

    /** Puts the cursor textOffset characters into the text of a target of findTarget (clamped to it), without scrolling. */
    const placeCursor = (target, textOffset) => {
        const at = target.at + Math.max(0, Math.min(textOffset || 0, target.size));
        editor.view.dispatch(editor.state.tr.setSelection(TextSelection.create(editor.state.doc, at)));
    };

    /**
     * Scrolls the element of a target of findTarget to the top of the visible area (the pane's scroll-padding-top keeps
     * it below the breadcrumbs): always with toTop, else only if it is not in view.
     */
    const scrollToTarget = (target, toTop) => {
        const dom = editor.view.nodeDOM(target.pos);
        if (!(dom instanceof Element)) {
            return;
        }
        const rect = dom.getBoundingClientRect();
        const area = visibleArea(scrollParent(host));
        if (toTop || rect.top < area.top + crumbsHeight() || rect.bottom > area.bottom) {
            dom.scrollIntoView({ block: 'start' });
        }
    };

    /** Reports the element at the cursor when it, or the offset in it, changed. */
    const reportCursor = state => {
        const element = currentElement(state);
        const cursor = element ? [element.kind, element.key, element.textBlockKey, element.offset] : [null, null, null, 0];
        const id = cursor.join('|');
        if (id !== lastCursor) {
            lastCursor = id;
            call('CursorChanged', ...cursor);
        }
    };

    /**
     * Reports where the section bar goes: at the marking box's bottom (relative to .ne-editor-pane), but at least
     * barHeight above the visible bottom of the scrolling pane; and whether the box is visible at all (never before a
     * cursor was reported for the shown book). The marking runs from the first segment's top to the last segment's
     * bottom; the bar hangs at the last one. barHeight is the bar's current height (it may wrap into two lines;
     * the last measured one while it is hidden, see measureBar), also given to the marking's gap below as --bar-height.
     */
    const reportBox = () => {
        boxFrame = 0;
        if (!root.isConnected) {
            return;
        }
        const pane = host.closest('.ne-editor-pane') ?? host;
        measureBar(pane.querySelector('.ne-section-bar'));
        const area = visibleArea(scrollParent(host));
        const first = root.querySelector('.ne-current-first');
        const ends = root.querySelectorAll('.ne-current-last');
        const last = ends.length > 0 ? ends[ends.length - 1] : null;
        const top = first && lastCursor !== undefined ? first.getBoundingClientRect().top : Infinity;
        const bottom = last && lastCursor !== undefined ? last.getBoundingClientRect().bottom : -Infinity;
        const visible = bottom > top && bottom > area.top && top < area.bottom;
        // A bar wrapped into more lines than the pane is high (a very narrow column) cannot be shown whole: it then
        // keeps half the pane, so it never starts above the pane (where its grip would be out of reach) and stays
        // right below the marking where that leaves room.
        const paneHeight = area.bottom - area.top;
        const kept = barHeight <= paneHeight ? barHeight : paneHeight / 2;
        const barTop = visible ? Math.min(bottom, area.bottom - kept) - pane.getBoundingClientRect().top : 0;
        if (lastBox && lastBox.visible === visible && Math.abs(lastBox.barTop - barTop) < 1) {
            return;
        }
        lastBox = { barTop, visible };
        call('SectionBoxMoved', barTop, visible);
    };
    const scheduleBox = () => {
        boxFrame ||= requestAnimationFrame(reportBox);
    };

    /**
     * The height of the breadcrumbs C# shows on top of the scrolling pane (.ne-crumbs in the .ne-editor-pane, sticky):
     * the text under them is not visible.
     */
    const crumbsHeight = () => host.closest('.ne-editor-pane')?.querySelector('.ne-crumbs')?.offsetHeight ?? 0;

    /**
     * The key of the top visible element: the first top-level node (heading or text block) whose bottom is below the
     * top of the scrolling pane's visible part (below the breadcrumbs); the last node when all are above it; null for an
     * empty document or while the editor is hidden. The nodes are in order, so a binary search measures only a few.
     */
    const topElementKey = () => {
        if (host.closest('[hidden]')) {
            return null;
        }
        const view = editor.view;
        const doc = view.state.doc;
        const offsets = [];
        doc.forEach((node, offset) => offsets.push(offset));
        if (offsets.length === 0) {
            return null;
        }
        const top = visibleArea(scrollParent(host)).top + crumbsHeight();
        let low = 0;
        let high = offsets.length - 1;
        while (low < high) {
            const middle = (low + high) >> 1;
            const dom = view.nodeDOM(offsets[middle]);
            if (dom instanceof Element && dom.getBoundingClientRect().bottom > top) {
                high = middle;
            } else {
                low = middle + 1;
            }
        }
        return doc.child(low).attrs.key ?? null;
    };
    // The key last reported as TopBlockChanged; undefined before the first report for the shown document.
    let lastTop;
    let topFrame = 0;
    /** Reports the top visible element (for the breadcrumbs) when it changed. */
    const reportTop = () => {
        cancelAnimationFrame(topFrame);
        topFrame = 0;
        if (!root.isConnected) {
            return;
        }
        const key = topElementKey();
        if (key !== lastTop) {
            lastTop = key;
            call('TopBlockChanged', key);
        }
    };
    const scheduleTop = () => {
        topFrame ||= requestAnimationFrame(reportTop);
    };
    /** Scrolling, resizing and edits move the marking box and may bring another element to the top. */
    const schedulePlaces = () => {
        scheduleBox();
        scheduleTop();
    };
    // Resizing the editor (e.g. the gap below the marking) or the bar (one line or two) moves the box too, and may bring
    // another element to the top.
    const resizes = new ResizeObserver(schedulePlaces);
    /**
     * Observes the bar's size and takes its current height. While it is hidden (offsetHeight 0) the last measured
     * height stays, so hiding and showing a two-line bar does not move the text; options.barHeight only counts until
     * the bar was first measured.
     */
    const measureBar = bar => {
        if (bar !== observedBar) {
            if (observedBar) {
                resizes.unobserve(observedBar);
            }
            if (bar) {
                resizes.observe(bar);
            }
            observedBar = bar;
        }
        const height = bar && bar.offsetHeight > 0 ? bar.offsetHeight : barHeight;
        if (height !== barHeight) {
            barHeight = height;
            root.style.setProperty('--bar-height', `${height}px`);
        }
    };
    // Read by ProseMirror at each scroll into view: the line being typed in or moved to stays above the section bar
    // and below the breadcrumbs.
    const scrollThreshold = { get top() { return crumbsHeight(); }, right: 0, left: 0, get bottom() { return barHeight + 8; } };
    const scrollMargin = { get top() { return crumbsHeight() + 5; }, right: 5, left: 5, get bottom() { return barHeight + 8; } };

    const editor = new Editor({
        element: root,
        extensions: [
            Doc,
            Heading,
            TextBlock.configure({
                onChipClicked: noteId => call('ChipClicked', noteId),
                onChipRemoved: (blockKey, noteId) => call('ChipRemoved', blockKey, noteId),
            }),
            Para,
            Text,
            BlockRef.configure({ onClicked: id => call('ReferenceClicked', id) }),
            PersonRef.configure({ onClicked: id => call('PersonClicked', id) }),
            SourceCite.configure({
                onClicked: id => call('SourceClicked', id),
                onEdit: (id, key, offset) => call('CitationEdit', id, key, offset),
                clickDelay: options.citeClickDelay ?? 250,
            }),
            ImageNode.configure({
                load: path => dotnet.invokeMethodAsync('LoadImage', path),
                onEdit: (key, offset) => call('ImageEdit', key, offset),
            }),
            Bold,
            Italic,
            HardBreak.extend({
                addKeyboardShortcuts() {
                    return { 'Shift-Enter': () => this.editor.commands.setHardBreak() };
                },
            }),
            History,
            Dropcursor,
            Keys.configure({ onSectionCommand: name => call('SectionCommand', name), onUndoRequested: () => call('UndoRequested') }),
            UniqueKeys,
            FixedHeadings,
            MarkedNodes.configure({ marked: () => marked }),
            MarkdownStars,
            GlossaryMarks.configure({ marks: () => glossaryMarks, onClicked: key => call('GlossaryClicked', key) }),
            RepetitionMarks.configure({ marks: () => repetitionMarks }),
        ],
        content: { type: 'doc', content: [{ type: 'textBlock', attrs: { key: newKey() }, content: [{ type: 'para' }] }] },
        editorProps: {
            attributes: { class: 'ne-doc', spellcheck: 'true' },
            // The section bar covers the pane's bottom: the line being typed in or moved to stays above it.
            scrollThreshold,
            scrollMargin,
            // An image in the clipboard goes to C# (it saves the file and inserts the block); the document is not changed here.
            handlePaste: (view, event) => {
                // A clipboard with text next to the picture (a spreadsheet, Word) is a text paste.
                if ((event.clipboardData?.getData('text/plain') ?? '').trim() !== '') {
                    return false;
                }
                const images = clipboardImages(event);
                if (images.length === 0) {
                    return false;
                }
                // One picture is often offered in several formats (PNG, BMP, ...): only the first is taken.
                const { file, type } = images[0];
                readBase64(file).then(base64 => call('ImagePasted', base64, type), error => console.error(error));
                return true;
            },
            handleDOMEvents: {
                // Whole text blocks dragged out of this editor are announced, so the other half's outline can take them.
                dragstart: view => {
                    setTimeout(() => {
                        const keys = draggedBlockKeys(view.dragging);
                        if (keys) {
                            call('BlocksDragStarted', JSON.stringify(keys));
                        }
                    });
                    return false;
                },
                dragend: () => {
                    call('BlocksDragEnded');
                    return false;
                },
                drop: (view, event) => {
                    if (view.dragging) {
                        // A block or text moved within the editor.
                        return false;
                    }
                    event.preventDefault();
                    const source = [...editorViews].find(other => other !== view && other.dragging);
                    if (source) {
                        // From the other half: whole text blocks move there (C# saves both); text inside a block does not.
                        const keys = draggedBlockKeys(source.dragging);
                        if (keys) {
                            call('BlocksDropped', JSON.stringify(keys), dropTarget(view, event));
                        }
                        return true;
                    }
                    // From outside the editors: a note card, or the marked range dragged by the grip of the section bar
                    // (it starts outside ProseMirror, so no view is dragging). C# tells them apart by what it records
                    // as dragged; a range lands on the element under the pointer.
                    call('NoteDropped', dropTarget(view, event), dropElement(view, event));
                    return true;
                },
            },
        },
        // Dates and reference labels set by setBlockDates and setRefLabels are no edit: they are not reported (nothing to
        // save).
        // The whole document is large (all blocks with their attributes): it is not sent with every keystroke, but once
        // the typing pauses, or when C# takes it to save (takePendingDocument). Typing itself is reported cheaply.
        onUpdate: ({ transaction }) => {
            if (!transaction.getMeta(shownOnlyKey)) {
                documentEdited();
            }
        },
        onSelectionUpdate: ({ editor: e }) => reportCursor(e.state),
        // A click on the place the selection already has changes no selection; after a new book it places the cursor.
        // The focus is reported even where the cursor already is (the cursor report skips an unchanged cursor): in a
        // split view it makes this editor's half the active one.
        onFocus: ({ editor: e }) => {
            call('EditorFocused');
            reportCursor(e.state);
        },
        onTransaction: schedulePlaces,
    });

    editorViews.add(editor.view);

    // An edit not yet sent as DocumentChanged, the timer that sends it, and when Typing was reported last.
    const changeDelay = options.changeDelay ?? 400;
    const typingInterval = options.typingInterval ?? 1000;
    let unsentChange = false;
    let changeTimer = 0;
    let typingAt = -Infinity;
    const dropUnsentChange = () => {
        clearTimeout(changeTimer);
        changeTimer = 0;
        unsentChange = false;
    };
    const sendChange = () => {
        if (unsentChange) {
            dropUnsentChange();
            call('DocumentChanged', JSON.stringify(editor.getJSON()));
        }
    };
    function documentEdited() {
        const now = performance.now();
        if (now - typingAt >= typingInterval) {
            typingAt = now;
            call('Typing');
        }

        unsentChange = true;
        clearTimeout(changeTimer);
        if (changeDelay <= 0) {
            sendChange();
        } else {
            changeTimer = setTimeout(sendChange, changeDelay);
        }
    }
    installDragHelpers();

    // Scrolling (of any pane; the frames and the checks for a change keep that cheap) and resizing move the box too, and
    // may bring another element to the top.
    document.addEventListener('scroll', schedulePlaces, { capture: true, passive: true });
    window.addEventListener('resize', schedulePlaces);
    resizes.observe(root);

    return {
        /**
         * Shows a new document (no change event, fresh undo history). With keepCursor (the same book again) the cursor
         * stays near where it was and is reported, but only if one had been reported for the previous document.
         * Otherwise (another book, or no cursor placed yet) the cursor is not reported (for another book the selection
         * goes to the document's start): it is first reported when the user places it (a selection change, or focusing
         * the editor) or an element is revealed.
         */
        setDocument(json, showChips, keepCursor) {
            const doc = editor.schema.nodeFromJSON(JSON.parse(json));
            doc.check();
            // C# took what was typed before it sent this document; a change still unsent belongs to the old one.
            dropUnsentChange();
            if (!keepCursor) {
                clearImageCache();
            }
            const selection = keepCursor
                ? TextSelection.near(doc.resolve(Math.min(editor.state.selection.from, doc.content.size)))
                : TextSelection.atStart(doc);
            editor.view.updateState(EditorState.create({ doc, plugins: editor.state.plugins, selection }));
            root.classList.toggle('show-chips', showChips);
            // updateState raises no selection update, but the cursor may now be in another element.
            const placed = lastCursor !== undefined;
            lastCursor = undefined;
            if (keepCursor && placed) {
                reportCursor(editor.state);
            }
            scheduleBox();
            // The top element of a new document is reported even if its key is the same.
            lastTop = undefined;
            reportTop();
        },
        /**
         * Puts the cursor at the start of the text of the heading, text block or detail with the key (null: the start
         * of the document), or textOffset characters into that text (clamped to it), and scrolls it into view; an
         * unknown key does nothing. With focus false the editor does not take the focus (e.g. the other half of a
         * split view keeps it).
         */
        /** The split button of the section bar: Ctrl+Enter at the cursor, with the focus back in the editor. */
        splitAtCursor() {
            editor.chain().focus().command(splitTextBlock).run();
        },
        /**
         * The B and I buttons of the section bar: sets or removes bold or italic on the selected text (at a cursor: for
         * what is typed next), as Ctrl+B and Ctrl+I do, with the focus back in the editor. Other names do nothing.
         */
        toggleMark(name) {
            if (name === 'bold' || name === 'italic') {
                editor.chain().focus().toggleMark(name).run();
            }
        },
        /** The indent buttons of the section bar on a sub-point: Tab (+1) or Shift+Tab (−1) there, with the focus back in the editor. */
        shiftDepth(delta) {
            editor.chain().focus().command(shiftDepth(delta)).run();
        },
        reveal(key, textOffset = 0, focus = true) {
            const target = findTarget(key);
            if (!target) {
                return;
            }
            placeCursor(target, textOffset);
            // The user types on right there; a text field that has the focus meanwhile (e.g. renaming an outline
            // heading after a double click) keeps it.
            const active = document.activeElement;
            if (focus && !(active instanceof HTMLInputElement || active instanceof HTMLTextAreaElement || active instanceof HTMLSelectElement)) {
                editor.view.focus();
            }
            // ProseMirror scrolls to the selection only while the editor has the focus, and focus() does not scroll.
            scrollToTarget(target, false);
            reportTop();
        },
        /**
         * Shows a book view again at its place (spec 2, the second view's tab opened again): the cursor goes back to
         * the element cursorKey at textOffset (as reveal places it, but without scrolling to it and without the
         * focus), and the element topKey is scrolled to the top of the visible area, below the breadcrumbs. Without
         * topKey the cursor's element is scrolled into view if it is not; unknown keys are ignored.
         */
        restorePlace(cursorKey, textOffset = 0, topKey = null) {
            const cursor = cursorKey ? findTarget(cursorKey) : null;
            if (cursor) {
                placeCursor(cursor, textOffset);
            }
            const top = topKey ? findTarget(topKey) : null;
            if (top) {
                scrollToTarget(top, true);
            } else if (cursor) {
                scrollToTarget(cursor, false);
            }
            reportTop();
        },
        /**
         * Marks the nodes of the range: nodes is an array of { key, ownTextOnly } (empty: no marking). The list stays
         * for later documents (setDocument); keys a document does not hold are ignored.
         */
        setMarked(nodes) {
            marked = new Map(nodes.map(node => [node.key, node.ownTextOnly === true]));
            editor.view.dispatch(editor.state.tr.setMeta(markedKey, true).setMeta('addToHistory', false));
        },
        /**
         * Sets the dates of the text blocks with the given keys: list is an array of { key, dates, datesTitle } (null:
         * none). The document, the cursor and the undo history stay; no change is reported. Unknown keys are ignored.
         */
        setBlockDates(list) {
            const byKey = new Map(list.map(item => [item.key, item]));
            const tr = editor.state.tr;
            editor.state.doc.forEach((node, offset) => {
                const item = node.type.name === 'textBlock' ? byKey.get(node.attrs.key) : undefined;
                const dates = item?.dates ?? null;
                const datesTitle = item?.datesTitle ?? null;
                if (item && (dates !== node.attrs.dates || datesTitle !== node.attrs.datesTitle)) {
                    tr.setNodeMarkup(offset, undefined, { ...node.attrs, dates, datesTitle });
                }
            });
            if (tr.docChanged) {
                editor.view.dispatch(tr.setMeta('addToHistory', false).setMeta(shownOnlyKey, true));
            }
        },
        /**
         * Sets the repetition marks (see repetitionDecorations): marks is an array of { key, start, length, kind, title },
         * the whole set (an empty one removes all), kept for later documents. The document, the cursor and the undo
         * history stay; no change is reported.
         */
        setRepetitionMarks(marks) {
            repetitionMarks = marks ?? [];
            editor.view.dispatch(editor.state.tr.setMeta(repetitionKey, true).setMeta('addToHistory', false).setMeta(shownOnlyKey, true));
        },
        /**
         * Shows the current labels of the references: list is an array of { id, label, title, missing }. Reference
         * nodes take the new labels, and a reference typed as text becomes a node (see updateRefs). The document stays
         * otherwise, the cursor is kept (mapped across a conversion before it), nothing goes into the undo history and
         * no change is reported. Ids the document does not hold are ignored.
         */
        setRefLabels(list) {
            const labels = new Map(list.map(item => [String(item.id).toLowerCase(),
                { label: item.label ?? '', title: item.title ?? '', missing: item.missing === true, foreign: item.foreign === true }]));
            const tr = editor.state.tr;
            updateRefs(tr, editor.state.doc, labels, editor.state.selection);
            if (tr.docChanged) {
                editor.view.dispatch(tr.setMeta('addToHistory', false).setMeta(shownOnlyKey, true));
            }
        },
        /**
         * Shows what the book holds of the appendix: people and sources are arrays of { id, label, title, missing }
         * (see updateAppendix), marks an array of { key, start, length, title, entryKey } (see glossaryDecorations),
         * kept for later documents. The document stays otherwise, the cursor is kept, nothing goes into the undo history
         * and no change is reported.
         */
        setAppendixLabels(people, sources, marks) {
            const byId = list => new Map((list ?? []).map(item => [String(item.id).toLowerCase(),
                { label: item.label ?? '', title: item.title ?? '', missing: item.missing === true }]));
            glossaryMarks = marks ?? [];
            const tr = editor.state.tr;
            updateAppendix(tr, editor.state.doc, byId(people), byId(sources), editor.state.selection);
            editor.view.dispatch(tr.setMeta(glossaryKey, true).setMeta('addToHistory', false).setMeta(shownOnlyKey, true));
        },
        /**
         * The document as DocumentChanged would send it, if there is an edit not sent yet (it is then not sent later);
         * null if everything was sent. C# calls it before it saves.
         */
        takePendingDocument() {
            if (!unsentChange) {
                return null;
            }

            dropUnsentChange();
            return JSON.stringify(editor.getJSON());
        },

        destroy() {
            dropUnsentChange();
            cancelAnimationFrame(boxFrame);
            cancelAnimationFrame(topFrame);
            resizes.disconnect();
            document.removeEventListener('scroll', schedulePlaces, { capture: true });
            window.removeEventListener('resize', schedulePlaces);
            editorViews.delete(editor.view);
            editor.destroy();
            root.remove();
        },
    };
}
