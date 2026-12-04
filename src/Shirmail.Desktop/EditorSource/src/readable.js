// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Based on Shirmail, created by Lejiww
//
// Readable colours on screen. Text keeps the colours it was given (a signature pasted from another
// program is often black, a highlight is light): on the editor's surface, in the dark theme above
// all, such text could not be read. Text whose colour is too close to what is behind it is shown
// in a readable shade of the same hue; the content, and so the message sent, keeps its own colours.

import { Extension } from '@tiptap/core';
import { Plugin, PluginKey } from '@tiptap/pm/state';
import { Decoration, DecorationSet } from '@tiptap/pm/view';

// Below this contrast ratio (WCAG AA for body text), coloured text is shown in a readable shade.
const MIN_CONTRAST = 4.5;

const key = new PluginKey('shirmailReadable');
let probe = null;
const parsed = new Map();

/** A CSS colour as [r, g, b] (0-255), or null when it cannot be read (or is transparent). */
export function parseColor(value) {
  if (typeof value !== 'string' || !value.trim()) {
    return null;
  }
  if (parsed.has(value)) {
    return parsed.get(value);
  }
  probe = probe || document.createElement('canvas').getContext('2d');
  // An invalid colour leaves the previous one: start from a sentinel to tell them apart.
  probe.fillStyle = '#010203';
  probe.fillStyle = value;
  const normalized = String(probe.fillStyle);
  let rgb = null;
  const hex = /^#([0-9a-f]{6})$/i.exec(normalized);
  if (hex) {
    const n = parseInt(hex[1], 16);
    rgb = [(n >> 16) & 255, (n >> 8) & 255, n & 255];
  } else {
    const rgba = /^rgba?\((\d+),\s*(\d+),\s*(\d+)(?:,\s*([\d.]+))?\)$/i.exec(normalized);
    if (rgba && (rgba[4] === undefined || Number(rgba[4]) > 0.5)) {
      rgb = [Number(rgba[1]), Number(rgba[2]), Number(rgba[3])];
    }
  }
  if (rgb && normalized === '#010203' && !/^#?010203$/i.test(value.trim())) {
    rgb = null;
  }
  parsed.set(value, rgb);
  return rgb;
}

function luminance([r, g, b]) {
  const channel = (c) => {
    const s = c / 255;
    return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4;
  };
  return 0.2126 * channel(r) + 0.7152 * channel(g) + 0.0722 * channel(b);
}

export function contrast(a, b) {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (hi + 0.05) / (lo + 0.05);
}

function toHsl([r, g, b]) {
  const [rn, gn, bn] = [r / 255, g / 255, b / 255];
  const max = Math.max(rn, gn, bn);
  const min = Math.min(rn, gn, bn);
  const l = (max + min) / 2;
  if (max === min) {
    return [0, 0, l];
  }
  const d = max - min;
  const s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
  const h = max === rn ? (gn - bn) / d + (gn < bn ? 6 : 0) : max === gn ? (bn - rn) / d + 2 : (rn - gn) / d + 4;
  return [h / 6, s, l];
}

function fromHsl([h, s, l]) {
  if (s === 0) {
    const v = Math.round(l * 255);
    return [v, v, v];
  }
  const q = l < 0.5 ? l * (1 + s) : l + s - l * s;
  const p = 2 * l - q;
  const hue = (t) => {
    const u = t < 0 ? t + 1 : t > 1 ? t - 1 : t;
    if (u < 1 / 6) return p + (q - p) * 6 * u;
    if (u < 1 / 2) return q;
    if (u < 2 / 3) return p + (q - p) * (2 / 3 - u) * 6;
    return p;
  };
  return [hue(h + 1 / 3), hue(h), hue(h - 1 / 3)].map((v) => Math.round(v * 255));
}

/**
 * The colour to show for text of colour `text` on `background`: null when the colour itself reads well,
 * else the same hue made lighter (dark background) or darker (light background) until it does;
 * `fallback` when no shade of it reads well enough.
 */
export function readableColor(text, background, minimum, fallback) {
  if (contrast(text, background) >= minimum) {
    return null;
  }
  const darkBackground = luminance(background) < 0.5;
  const [h, s, l] = toHsl(text);
  // From the mirrored lightness towards the far end: the first shade that reads well.
  const start = darkBackground ? Math.max(1 - l, 0.6) : Math.min(1 - l, 0.4);
  for (let step = 0; step <= 10; step++) {
    const candidate = darkBackground ? start + ((1 - start) * step) / 10 : start - (start * step) / 10;
    const rgb = fromHsl([h, s, candidate]);
    if (contrast(rgb, background) >= minimum) {
      return `rgb(${rgb[0]}, ${rgb[1]}, ${rgb[2]})`;
    }
  }
  return fallback;
}

function cssVariable(name) {
  return getComputedStyle(document.documentElement).getPropertyValue('--' + name).trim();
}

/** Display-only colours of the coloured and highlighted text of the document. */
function decorations(doc) {
  const surface = parseColor(cssVariable('surface')) || parseColor(getComputedStyle(document.body).backgroundColor);
  const pageText = parseColor(cssVariable('text')) || parseColor(getComputedStyle(document.body).color);
  const darkText = parseColor(cssVariable('html-text')) || [32, 33, 36];
  if (!surface || !pageText) {
    return DecorationSet.empty;
  }
  const found = [];
  doc.descendants((node, pos) => {
    if (!node.isText) {
      return true;
    }
    let color = null;
    let highlight = null;
    for (const mark of node.marks) {
      if (mark.type.name === 'textStyle' && mark.attrs.color) {
        color = parseColor(mark.attrs.color);
      } else if (mark.type.name === 'highlight') {
        // A highlight without a colour is the browser's yellow <mark>.
        highlight = parseColor(mark.attrs.color || '#FFFF00');
      }
    }
    const background = highlight || surface;
    const text = color || pageText;
    if (!color && !highlight) {
      return false;
    }
    const fallback = contrast(darkText, background) >= contrast(pageText, background)
      ? `rgb(${darkText[0]}, ${darkText[1]}, ${darkText[2]})`
      : `rgb(${pageText[0]}, ${pageText[1]}, ${pageText[2]})`;
    const shown = readableColor(text, background, MIN_CONTRAST, fallback);
    if (shown) {
      found.push(Decoration.inline(pos, pos + node.nodeSize, { style: `color: ${shown}` }));
    }
    return false;
  });
  return DecorationSet.create(doc, found);
}

/** Recomputes the readable colours (the theme changed). */
export function refreshReadableColors(view) {
  view.dispatch(view.state.tr.setMeta(key, true).setMeta('addToHistory', false));
}

export const ReadableColors = Extension.create({
  name: 'shirmailReadableColors',
  addProseMirrorPlugins() {
    return [
      new Plugin({
        key,
        state: {
          init: (_, state) => decorations(state.doc),
          apply: (tr, previous) => (tr.docChanged || tr.getMeta(key) ? decorations(tr.doc) : previous.map(tr.mapping, tr.doc)),
        },
        props: {
          decorations(state) {
            return key.getState(state);
          },
        },
      }),
    ];
  },
});
