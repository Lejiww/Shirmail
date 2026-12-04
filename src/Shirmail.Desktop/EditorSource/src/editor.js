// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww
//
// WYSIWYG message editor of Shirmail: TipTap on ProseMirror, hosted in the system web view.
// The toolbar is native (Avalonia); this page only edits and talks to the host through
// window.chrome.webview (messages are JSON strings).

import { Editor } from '@tiptap/core';
import StarterKit from '@tiptap/starter-kit';
import TextAlign from '@tiptap/extension-text-align';
import { TextStyle, Color } from '@tiptap/extension-text-style';
import Highlight from '@tiptap/extension-highlight';
import { TableKit } from '@tiptap/extension-table';
import Image from '@tiptap/extension-image';
import { Placeholder } from '@tiptap/extensions';
import { ReadableColors, refreshReadableColors } from './readable.js';

const MAX_IMAGE_BYTES = 2 * 1024 * 1024;
// Same limit as the host (ComposeRules.MaxAttachmentBytes): larger files are refused there anyway.
const MAX_ATTACHMENT_BYTES = 25 * 1024 * 1024;
const ALLOWED_LINK = /^(https?:|mailto:)/i;
const bridge = window.chrome && window.chrome.webview;

function post(message) {
  if (bridge) {
    bridge.postMessage(JSON.stringify(message));
  }
}

const QUOTE_MARKER = 'data-shirmail-quote';
let editor = null;
let changeTimer = 0;
// Quoted original of a reply or forward: shown as is, below and outside the editable text, so the
// editor schema never rewrites it (layout tables of newsletters would not survive), and sent with it.
let quote = '';

function splitQuote(html) {
  const doc = new DOMParser().parseFromString(html || '', 'text/html');
  const block = doc.body.querySelector('[' + QUOTE_MARKER + ']');
  if (!block) {
    return { body: html || '', quote: '' };
  }
  block.remove();
  return { body: doc.body.innerHTML, quote: block.outerHTML };
}

function showQuote() {
  const host = document.getElementById('quote');
  host.hidden = !quote;
  document.body.classList.toggle('no-quote', !quote);
  // Already sanitized when the original was received; the page's CSP blocks scripts and remote content.
  host.innerHTML = quote;
}

// What the user wrote, formatted: the editor's content without the signature ("-- " paragraph and after).
function ownHtml() {
  const doc = new DOMParser().parseFromString(editor.isEmpty ? '' : editor.getHTML(), 'text/html');
  const blocks = Array.from(doc.body.children);
  const start = blocks.findIndex((el) => /^--\s?(<br\s*\/?>|$)/i.test(el.innerHTML.trim()));
  if (start >= 0) {
    blocks.slice(start).forEach((el) => el.remove());
  }
  let last = doc.body.lastElementChild;
  while (last && !last.textContent.trim() && !last.querySelector('img')) {
    last.remove();
    last = doc.body.lastElementChild;
  }
  return doc.body.innerHTML;
}

function content() {
  const body = editor.isEmpty ? '' : editor.getHTML();
  const quoteText = quote ? document.getElementById('quote').innerText.trim() : '';
  const text = editor.getText({ blockSeparator: '\n\n' });
  return {
    html: quote ? body + quote : body,
    text: quoteText ? text + '\n\n' + quoteText : text,
    // What the user wrote, without the quoted original (the host looks for a forgotten attachment in it).
    own: text,
    ownHtml: ownHtml(),
    empty: editor.isEmpty && !quote,
  };
}

function notifyChanged() {
  clearTimeout(changeTimer);
  changeTimer = setTimeout(() => post({ type: 'changed', ...content() }), 200);
}

function notifyState() {
  const align = ['left', 'center', 'right', 'justify'].find((a) => editor.isActive({ textAlign: a })) || 'left';
  const heading = [1, 2, 3].find((level) => editor.isActive('heading', { level })) || 0;
  post({
    type: 'state',
    bold: editor.isActive('bold'),
    italic: editor.isActive('italic'),
    underline: editor.isActive('underline'),
    strike: editor.isActive('strike'),
    bulletList: editor.isActive('bulletList'),
    orderedList: editor.isActive('orderedList'),
    blockquote: editor.isActive('blockquote'),
    link: editor.isActive('link'),
    table: editor.isActive('table'),
    heading,
    align,
    canUndo: editor.can().undo(),
    canRedo: editor.can().redo(),
  });
}

function readImage(file) {
  return new Promise((resolve) => {
    if (!file || !/^image\/(png|jpeg|gif|webp)$/i.test(file.type) || file.size > MAX_IMAGE_BYTES) {
      resolve(null);
      return;
    }
    const reader = new FileReader();
    reader.onload = () => resolve(typeof reader.result === 'string' ? reader.result : null);
    reader.onerror = () => resolve(null);
    reader.readAsDataURL(file);
  });
}

function readBase64(file) {
  return new Promise((resolve) => {
    const reader = new FileReader();
    reader.onload = () => {
      const result = typeof reader.result === 'string' ? reader.result : '';
      const comma = result.indexOf(',');
      resolve(comma >= 0 ? result.slice(comma + 1) : null);
    };
    reader.onerror = () => resolve(null);
    reader.readAsDataURL(file);
  });
}

// Pasted or dropped files: small pictures go into the text, anything else becomes an attachment.
async function insertFiles(files, view, position) {
  for (const file of files) {
    if (!file) {
      continue;
    }
    const src = await readImage(file);
    if (src) {
      const node = view.state.schema.nodes.image.create({ src });
      const tr = position == null ? view.state.tr.replaceSelectionWith(node) : view.state.tr.insert(position, node);
      view.dispatch(tr);
      continue;
    }
    if (file.size > MAX_ATTACHMENT_BYTES) {
      post({ type: 'attachTooLarge' });
      continue;
    }
    const data = await readBase64(file);
    if (data != null) {
      post({ type: 'attach', name: file.name || '', data });
    }
  }
}

const commands = {
  bold: () => editor.chain().focus().toggleBold().run(),
  italic: () => editor.chain().focus().toggleItalic().run(),
  underline: () => editor.chain().focus().toggleUnderline().run(),
  strike: () => editor.chain().focus().toggleStrike().run(),
  bulletList: () => editor.chain().focus().toggleBulletList().run(),
  orderedList: () => editor.chain().focus().toggleOrderedList().run(),
  blockquote: () => editor.chain().focus().toggleBlockquote().run(),
  heading: (level) => (Number(level) > 0
    ? editor.chain().focus().toggleHeading({ level: Number(level) }).run()
    : editor.chain().focus().setParagraph().run()),
  align: (value) => editor.chain().focus().setTextAlign(['left', 'center', 'right', 'justify'].includes(value) ? value : 'left').run(),
  color: (value) => (value ? editor.chain().focus().setColor(String(value)).run() : editor.chain().focus().unsetColor().run()),
  highlight: (value) => (value ? editor.chain().focus().setHighlight({ color: String(value) }).run() : editor.chain().focus().unsetHighlight().run()),
  link: (value) => {
    const href = String(value || '').trim();
    if (!href) {
      return editor.chain().focus().extendMarkRange('link').unsetLink().run();
    }
    if (!ALLOWED_LINK.test(href)) {
      return false;
    }
    return editor.chain().focus().extendMarkRange('link').setLink({ href }).run();
  },
  table: () => editor.chain().focus().insertTable({ rows: 3, cols: 3, withHeaderRow: false }).run(),
  addRow: () => editor.chain().focus().addRowAfter().run(),
  addColumn: () => editor.chain().focus().addColumnAfter().run(),
  deleteRow: () => editor.chain().focus().deleteRow().run(),
  deleteColumn: () => editor.chain().focus().deleteColumn().run(),
  deleteTable: () => editor.chain().focus().deleteTable().run(),
  horizontalRule: () => editor.chain().focus().setHorizontalRule().run(),
  clearFormatting: () => editor.chain().focus().unsetAllMarks().clearNodes().run(),
  undo: () => editor.chain().focus().undo().run(),
  redo: () => editor.chain().focus().redo().run(),
  // A ready-made reply, at the caret: the host sends escaped paragraphs, the schema keeps only what it knows.
  insertContent: (value) => (typeof value === 'string' && value ? editor.chain().focus().insertContent(value).run() : false),
  image: (value) => (typeof value === 'string' && /^data:image\/(png|jpeg|gif|webp);base64,/i.test(value)
    ? editor.chain().focus().setImage({ src: value }).run()
    : false),
};

// Colours of the application theme, sent by the host: only known names, only rgba() values.
const COLOR_NAMES = ['text', 'muted', 'surface', 'border', 'link', 'quote', 'selection', 'html-background', 'html-text'];
const COLOR_VALUE = /^rgba\(\d{1,3},\d{1,3},\d{1,3},(?:0|1|0?\.\d{1,3})\)$/;

function applyTheme(message) {
  document.body.classList.toggle('dark', !!message.dark);
  const colors = message.colors && typeof message.colors === 'object' ? message.colors : {};
  for (const name of COLOR_NAMES) {
    const value = colors[name];
    if (typeof value === 'string' && COLOR_VALUE.test(value)) {
      document.documentElement.style.setProperty('--' + name, value);
    }
  }
  if (editor) {
    refreshReadableColors(editor.view);
  }
}

function create(message) {
  applyTheme(message);
  const parts = splitQuote(message.html);
  quote = parts.quote;
  showQuote();
  editor = new Editor({
    element: document.getElementById('editor'),
    extensions: [
      StarterKit.configure({
        codeBlock: false,
        link: {
          openOnClick: false,
          autolink: true,
          linkOnPaste: true,
          protocols: ['http', 'https', 'mailto'],
          isAllowedUri: (url) => ALLOWED_LINK.test(url),
          HTMLAttributes: { target: null, rel: 'noopener noreferrer' },
        },
      }),
      TextStyle,
      Color,
      Highlight.configure({ multicolor: true }),
      TextAlign.configure({ types: ['heading', 'paragraph'] }),
      TableKit.configure({ table: { resizable: false } }),
      Image.configure({ inline: false, allowBase64: true }),
      Placeholder.configure({ placeholder: message.placeholder || '' }),
      ReadableColors,
    ],
    content: parts.body,
    editorProps: {
      attributes: { 'aria-label': message.label || '', spellcheck: 'true' },
      handlePaste: (view, event) => {
        const files = Array.from(event.clipboardData ? event.clipboardData.files : []);
        if (files.length === 0) {
          return false;
        }
        insertFiles(files, view, null);
        return true;
      },
      handleDrop: (view, event) => {
        const files = Array.from(event.dataTransfer ? event.dataTransfer.files : []);
        if (files.length === 0) {
          return false;
        }
        const coordinates = view.posAtCoords({ left: event.clientX, top: event.clientY });
        insertFiles(files, view, coordinates ? coordinates.pos : null);
        return true;
      },
      // Links in the editor never navigate.
      handleClickOn: (view, pos, node, nodePos, event) => event.target && event.target.closest && !!event.target.closest('a'),
    },
    onUpdate: () => {
      notifyChanged();
      notifyState();
    },
    onSelectionUpdate: notifyState,
    onFocus: () => post({ type: 'focus' }),
  });
  editor.commands.focus('start', { scrollIntoView: false });
  // The reply is written above the quote: always open at the top.
  requestAnimationFrame(() => window.scrollTo(0, 0));
  notifyState();
  post({ type: 'changed', ...content() });
}

function onMessage(event) {
  let message = event.data;
  if (typeof message === 'string') {
    try {
      message = JSON.parse(message);
    } catch {
      return;
    }
  }
  if (!message || typeof message.type !== 'string') {
    return;
  }
  switch (message.type) {
    case 'init':
      if (!editor) {
        create(message);
      }
      break;
    case 'setContent':
      editor && editor.commands.setContent(message.html || '', { emitUpdate: true });
      break;
    case 'exec': {
      const command = commands[message.command];
      if (editor && command) {
        command(message.value);
        notifyState();
      }
      break;
    }
    case 'theme':
      applyTheme(message);
      break;
    case 'focus':
      editor && editor.commands.focus();
      break;
    default:
      break;
  }
}

// Shortcuts of the native window reach the host even when focus is in the web view.
document.addEventListener('keydown', (event) => {
  const mod = event.ctrlKey || event.metaKey;
  let name = null;
  if (mod && event.key === 'Enter') name = 'send';
  else if (mod && (event.key === 's' || event.key === 'S')) name = 'save';
  else if (event.key === 'Escape') name = 'close';
  else if (mod && (event.key === 'k' || event.key === 'K')) name = 'link';
  if (name) {
    event.preventDefault();
    post({ type: 'shortcut', name });
  }
});

// Nothing in the editor page may navigate or open windows.
window.open = () => null;
document.addEventListener('submit', (event) => event.preventDefault(), true);

window.shirmail = { content: () => (editor ? content() : null) };

if (bridge) {
  bridge.addEventListener('message', onMessage);
}
post({ type: 'ready' });
