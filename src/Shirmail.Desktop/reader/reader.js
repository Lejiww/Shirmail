// SPDX-License-Identifier: AGPL-3.0-or-later
// Copyright (C) 2026 Lejiww and Shirmail contributors
// Shows a sanitized message in the reader page, or a whole conversation, one card per
// message. The message's own markup never runs: it is parsed as inert HTML, the page's policy
// refuses every script but this file, every request and every frame. In a conversation, each
// message lives in its own shadow root, so its styles cannot reach the others or the cards. The
// page fills a fixed area and scrolls by itself; the application is told of clicked links (it
// confirms before opening), of the keyboard shortcuts pressed here and of what is asked from a card.
// Texts come translated from the application; nothing here is shown to the user as is.
(() => {
  'use strict';

  const host = window.chrome && window.chrome.webview;
  const box = document.getElementById('message');
  const thread = document.getElementById('thread');
  const post = (message) => {
    if (host) {
      host.postMessage(JSON.stringify(message));
    }
  };

  const element = (tag, className, text) => {
    const node = document.createElement(tag);
    if (className) {
      node.className = className;
    }

    if (text !== undefined && text !== null) {
      node.textContent = text;
    }

    return node;
  };

  // ---- On a touch screen, a message wider than the screen (a newsletter, a big picture) is shrunk to its width,
  // as a whole: nothing to scroll sideways, and a pinch brings the details back. ----
  const touchScreen = window.matchMedia('(pointer: coarse)');
  const fitted = new WeakMap();
  const fitContent = (frame, content) => {
    const style = getComputedStyle(frame);
    const room = frame.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
    content.style.zoom = '';
    const width = content.scrollWidth;
    if (room > 0 && width > room + 1) {
      content.style.zoom = String(Math.max(0.2, room / width));
    }
  };
  const fitToWidth = (frame, content, root) => {
    if (!touchScreen.matches) {
      return;
    }

    const refit = () => fitContent(frame, content);
    refit();
    // Pictures come in after the first layout; the screen turns.
    (root || content).addEventListener('load', refit, true);
    const previous = fitted.get(frame);
    if (previous) {
      previous.disconnect();
    }

    let lastWidth = frame.clientWidth;
    const observer = new ResizeObserver(() => {
      if (frame.clientWidth !== lastWidth) {
        lastWidth = frame.clientWidth;
        refit();
      }
    });
    observer.observe(frame);
    fitted.set(frame, observer);
  };

  // ---- Addresses written as text (a web address, a mail address) become links. They open like the others:
  // the application shows the real address and asks first. Same rules as the application's own detection. ----
  const linkPattern = /\b(?:https?:\/\/|www\.)[^\s<>"]+|\b[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+/gi;
  const trailingPunctuation = '.,;:!?\'"»”’*';
  const openers = { ')': '(', ']': '[', '}': '{' };
  const countOf = (text, wanted) => text.split(wanted).length - 1;
  const maxLinks = 2000;

  // The punctuation of the sentence around an address is not part of it; a bracket it opened is.
  const trimLink = (written) => {
    let end = written.length;
    while (end > 0) {
      const last = written[end - 1];
      const part = written.slice(0, end);
      if (trailingPunctuation.includes(last) || (openers[last] && countOf(part, last) > countOf(part, openers[last]))) {
        end--;
      } else {
        break;
      }
    }

    return written.slice(0, end);
  };

  const addressOf = (written) => {
    if (/^www\./i.test(written)) {
      return written.length > 4 ? 'https://' + written : null;
    }

    if (/^https?:\/\//i.test(written)) {
      return written.length > written.indexOf('//') + 2 ? written : null;
    }

    return written.includes('@') ? 'mailto:' + written : null;
  };

  const linkify = (root) => {
    const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
    const nodes = [];
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
      const parent = node.parentElement;
      if (parent && !parent.closest('a, style, script, textarea, title, button, select')) {
        nodes.push(node);
      }
    }

    let made = 0;
    for (const node of nodes) {
      const text = node.nodeValue || '';
      const parts = [];
      let from = 0;
      linkPattern.lastIndex = 0;
      for (let match = linkPattern.exec(text); match && made < maxLinks; match = linkPattern.exec(text)) {
        const written = trimLink(match[0]);
        const address = addressOf(written);
        if (!address) {
          continue;
        }

        const link = document.createElement('a');
        link.setAttribute('href', address);
        link.textContent = written;
        parts.push(text.slice(from, match.index), link);
        from = match.index + written.length;
        linkPattern.lastIndex = from;
        made++;
      }

      if (parts.length > 0) {
        parts.push(text.slice(from));
        node.replaceWith(...parts);
      }

      if (made >= maxLinks) {
        break;
      }
    }
  };

  // Attributes of the message's <body> that shape its look; they move to the wrapper.
  const bodyAttributes = ['style', 'class', 'bgcolor', 'text', 'dir', 'lang', 'align'];

  // The message as inert nodes: its style sheets, then its body in a wrapper.
  const parseMessage = (html) => {
    const doc = new DOMParser().parseFromString(html, 'text/html');
    const styles = Array.from(doc.head.querySelectorAll('style'), (style) => document.importNode(style, true));
    const wrapper = document.createElement('div');
    for (const name of bodyAttributes) {
      const value = doc.body.getAttribute(name);
      if (value !== null) {
        wrapper.setAttribute(name, value);
      }
    }

    const background = doc.body.getAttribute('bgcolor');
    if (background) {
      wrapper.style.backgroundColor = background;
    }

    wrapper.append(...Array.from(doc.body.childNodes, (node) => document.importNode(node, true)));
    linkify(wrapper);
    return { styles, wrapper };
  };

  // A message alone: its HTML on its light page, or its text on the colours of the application. Nothing to
  // show yet (the next message loads): the page keeps its colours, so that it does not flash.
  const show = (message) => {
    document.body.classList.remove('thread');
    thread.replaceChildren();
    cards.clear();
    if (typeof message.text === 'string') {
      applyColors(message.colors || {});
      document.body.classList.add('plain');
      const text = element('pre', 'text', message.text);
      linkify(text);
      box.replaceChildren(text);
      fitted.get(box)?.disconnect();
    } else if (message.html === '') {
      box.replaceChildren();
    } else {
      document.body.classList.remove('plain');
      const { styles, wrapper } = parseMessage(message.html);
      box.replaceChildren(...styles, wrapper);
      fitToWidth(box, wrapper);
    }

    window.scrollTo(0, 0);
  };

  // ---- Quoted history: folded in a conversation, where the earlier messages are already shown ----

  const quoteSelectors = '.gmail_quote, blockquote[type="cite"], .moz-cite-prefix, .yahoo_quoted, #divRplyFwdMsg, #appendonsend, .OutlookMessageHeader';
  const headerPattern = /^\s*(From|De|Von|Da)\s*:[\s\S]{1,300}?(Sent|Envoyé|Gesendet|Inviato|Date)\s*:/i;
  const textOf = (nodes) => nodes.map((node) => node.textContent || '').join('');

  // Elements of the quoted history in an HTML message, or none when nothing else would be left.
  const htmlQuote = (wrapper) => {
    let start = wrapper.querySelector(quoteSelectors);
    if (!start) {
      start = Array.from(wrapper.querySelectorAll('div, p, hr')).find((node) => headerPattern.test((node.textContent || '').slice(0, 400)) && !node.querySelector('div div div'));
    }

    if (!start) {
      return [];
    }

    // The quote and everything after it, at its own level and at each level up to the wrapper.
    const hidden = [];
    let node = start;
    while (node && node !== wrapper) {
      if (node === start) {
        hidden.push(node);
      }

      for (let next = node.nextSibling; next; next = next.nextSibling) {
        hidden.push(next);
      }

      node = node.parentNode;
    }

    const previous = start.previousElementSibling;
    if (previous && previous.tagName === 'HR') {
      hidden.push(previous);
    }

    const all = (wrapper.textContent || '').replace(/\s+/g, '');
    const quoted = textOf(hidden).replace(/\s+/g, '');
    return all.length - quoted.length > 0 ? hidden : [];
  };

  // Line where the quoted history of a plain-text message starts, or -1.
  const textQuoteStart = (lines) => {
    for (let i = 0; i < lines.length; i++) {
      const line = lines[i];
      if (/^-{2,}\s*(Original Message|Message d'origine|Ursprüngliche Nachricht)/i.test(line)
          || (/^\s*(From|De|Von)\s*:/i.test(line) && lines.slice(i + 1, i + 4).some((next) => /^\s*(Sent|Envoyé|Gesendet|Date)\s*:/i.test(next)))) {
        return i;
      }

      if (line.startsWith('>') && lines.slice(i).every((next) => next.trim() === '' || next.startsWith('>'))) {
        let start = i;
        while (start > 0 && lines[start - 1].trim() === '') {
          start--;
        }

        return start > 0 && /:\s*$/.test(lines[start - 1]) ? start - 1 : i;
      }
    }

    return -1;
  };

  // ---- Conversation ----

  const cards = new Map();
  const quotesShown = new Set();
  let texts = {};
  let actions = false;

  const shadowStyle = [
    ':host { display: block; }',
    '.mail { display: flow-root; font-family: Inter, "Segoe UI", system-ui, sans-serif; font-size: 14px; line-height: 1.5; color: #202124; word-wrap: break-word; }',
    '.text { white-space: pre-wrap; margin: 0; font: inherit; }',
    'a { color: #0F766E; }',
    'blockquote { margin: 0 0 0 8px; padding-left: 10px; border-left: 3px solid #DADCE0; color: #5F6368; }',
    'img { max-width: 100%; height: auto; }',
    '.quoted { display: none !important; }',
  ].join('\n');

  const button = (className, label, onClick) => {
    const node = element('button', className, label);
    node.type = 'button';
    node.addEventListener('click', (event) => {
      event.stopPropagation();
      onClick();
    });
    return node;
  };

  // The body of a message, isolated in a shadow root; returns the elements of its quoted history.
  const renderBody = (container, item) => {
    const root = container.attachShadow({ mode: 'closed' });
    watchLinks(root);
    const style = element('style');
    style.textContent = shadowStyle;
    const mail = element('div', 'mail');
    let quoted = [];
    if (item.html !== null && item.html !== undefined) {
      const { styles, wrapper } = parseMessage(item.html);
      mail.append(wrapper);
      root.append(style, ...styles, mail);
      quoted = htmlQuote(wrapper);
      // Measured once the card is in the page.
      requestAnimationFrame(() => fitToWidth(container, mail, root));
    } else {
      const lines = (item.text || '').split(/\r?\n/);
      const start = textQuoteStart(lines);
      const visible = element('pre', 'text', (start > 0 ? lines.slice(0, start) : lines).join('\n').replace(/\s+$/, ''));
      mail.append(visible);
      if (start > 0 && visible.textContent.trim() !== '') {
        const rest = element('pre', 'text', '\n' + lines.slice(start).join('\n'));
        mail.append(rest);
        quoted = [rest];
      }

      linkify(mail);

      root.append(style, mail);
    }

    for (const node of quoted) {
      if (node.nodeType === Node.ELEMENT_NODE) {
        node.classList.add('quoted');
      } else if (node.nodeType === Node.TEXT_NODE && node.textContent.trim() !== '') {
        const span = element('span', 'quoted');
        node.replaceWith(span);
        span.append(node);
      }
    }

    return Array.from(root.querySelectorAll('.quoted'));
  };

  const avatar = (item, colors) => {
    const node = element('span', 'avatar', item.initial);
    node.setAttribute('aria-hidden', 'true');
    node.style.background = colors[item.avatarBrushKey] || '';
    node.style.color = colors[item.avatarBrushKey + '.Foreground'] || '';
    return node;
  };

  const renderOlder = (item) => {
    const card = element('div', 'older');
    card.append(button('olderButton', item.snippet, () => post({ type: 'older' })));
    return card;
  };

  const renderCard = (item, colors) => {
    if (item.kind === 'older') {
      return renderOlder(item);
    }

    const card = element('article', 'card');
    card.classList.toggle('expanded', item.expanded);
    card.classList.toggle('focused', item.focused);
    card.classList.toggle('unread', item.unread);

    const head = element('div', 'head');
    head.tabIndex = 0;
    head.setAttribute('role', 'button');
    head.setAttribute('aria-expanded', String(item.expanded));
    head.setAttribute('aria-label', [item.sender, item.fullDate, item.expanded ? item.recipients : item.snippet].join(', '));
    head.title = texts.toggle;
    const who = element('div', 'who');
    const line = element('div', 'line');
    line.append(element('span', 'name', item.sender));
    if (item.expanded && item.address && item.address !== item.sender) {
      line.append(element('span', 'address', item.address));
    }

    who.append(line, element('div', 'sub', item.expanded ? item.recipients : item.snippet));
    const date = element('span', 'date', item.date);
    date.title = item.fullDate;
    head.append(avatar(item, colors), who, date);
    head.addEventListener('click', () => post({ type: 'toggle', id: item.id }));
    head.addEventListener('keydown', (event) => {
      if (event.key === 'Enter' || event.key === ' ') {
        event.preventDefault();
        event.stopPropagation();
        post({ type: 'toggle', id: item.id });
      }
    });
    card.append(head);

    if (!item.expanded) {
      return card;
    }

    if (item.state === 'loading') {
      card.append(element('div', 'status', texts.loading));
      return card;
    }

    if (item.state === 'unavailable') {
      card.append(element('div', 'status error', item.error || ''));
      return card;
    }

    if (actions) {
      const bar = element('div', 'actions');
      bar.append(
        button('link', texts.reply, () => post({ type: 'action', id: item.id, action: 'Reply' })),
        button('link', texts.replyAll, () => post({ type: 'action', id: item.id, action: 'ReplyAll' })),
        button('link', texts.forward, () => post({ type: 'action', id: item.id, action: 'Forward' })));
      card.append(bar);
    }

    if (item.security && item.security.length > 0) {
      const security = element('div', 'notice security');
      for (const note of item.security) {
        security.append(element('span', 'note ' + note.severity, note.text));
      }
      card.append(security);
    }

    if (item.imagesNotice) {
      const notice = element('div', 'notice');
      notice.append(element('span', null, item.imagesNotice), button('link', texts.loadImages, () => post({ type: 'images', id: item.id })));
      card.append(notice);
    }

    const body = element('div', 'body');
    card.append(body);
    const quoted = renderBody(body, item);
    if (quoted.length > 0) {
      const apply = (shown) => {
        for (const node of quoted) {
          node.classList.toggle('quoted', !shown);
        }
      };
      const toggle = button('link quoteToggle', '', () => {
        const shown = !quotesShown.has(item.id);
        if (shown) {
          quotesShown.add(item.id);
        } else {
          quotesShown.delete(item.id);
        }

        apply(shown);
        toggle.textContent = shown ? texts.hideQuoted : texts.showQuoted;
        toggle.setAttribute('aria-expanded', String(shown));
      });
      const shown = quotesShown.has(item.id);
      apply(shown);
      toggle.textContent = shown ? texts.hideQuoted : texts.showQuoted;
      toggle.setAttribute('aria-expanded', String(shown));
      card.append(toggle);
    }

    if (item.files.length > 0) {
      const files = element('div', 'files');
      files.setAttribute('role', 'group');
      files.setAttribute('aria-label', texts.attachments);
      for (const file of item.files) {
        const chip = element('div', 'file');
        if (file.risky) {
          chip.classList.add('risky');
        }

        const open = button('fileOpen', '', () => post({ type: 'file', id: item.id, index: file.index }));
        open.title = file.tip;
        open.setAttribute('aria-label', texts.open + ' ' + file.name);
        const kind = element('span', 'kind', file.kind);
        kind.style.background = colors[file.kindBrushKey] || '';
        const label = element('span', 'fileLabel');
        label.append(element('span', 'fileName', file.name), element('span', 'fileSize', file.size));
        open.append(kind, label);
        const save = button('fileSave link', texts.save, () => post({ type: 'file', id: item.id, index: file.index, save: true }));
        save.setAttribute('aria-label', texts.save + ' ' + file.name);
        chip.append(open, save);
        files.append(chip);
      }

      card.append(files);
    }

    return card;
  };

  const applyColors = (colors) => {
    const names = {
      '--app': 'Brush.Surface.App',
      '--card': 'Brush.Surface.Card',
      '--hover': 'Brush.Surface.Hover',
      '--border': 'Brush.Border',
      '--divider': 'Brush.Divider',
      '--text': 'Brush.Text.Primary',
      '--muted': 'Brush.Text.Secondary',
      '--link': 'Brush.Text.Link',
      '--primary': 'Brush.Primary',
      '--page': 'Brush.Html.Background',
      '--warning': 'Brush.Warning',
    };
    for (const [name, key] of Object.entries(names)) {
      if (colors[key]) {
        document.documentElement.style.setProperty(name, colors[key]);
      }
    }
  };

  const showThread = (message) => {
    const model = message.model;
    const colors = message.colors || {};
    texts = model.texts;
    actions = model.actions === true;
    applyColors(colors);
    document.body.classList.remove('plain');
    document.body.classList.add('thread');
    box.replaceChildren();
    if (message.fresh) {
      thread.replaceChildren();
      cards.clear();
      quotesShown.clear();
    }

    // The bar: number of messages, unfold or fold them all.
    let bar = thread.querySelector(':scope > .threadBar');
    if (!bar) {
      bar = element('div', 'threadBar');
      thread.append(bar);
    }

    const anyCollapsed = model.items.some((item) => item.kind === 'older' || !item.expanded);
    bar.replaceChildren(
      element('span', 'count', texts.count),
      button('link', anyCollapsed ? texts.expandAll : texts.collapseAll, () => post({ type: anyCollapsed ? 'expandAll' : 'collapseAll' })));

    // Only the cards that changed are drawn again; the others keep their place and their state.
    const colorsKey = JSON.stringify(colors);
    const wanted = new Set();
    let focused = null;
    for (const item of model.items) {
      // The message's HTML (the bulk of a card) is compared as it is, not copied into the signature.
      const { html, ...card } = item;
      const signature = colorsKey + JSON.stringify(card);
      wanted.add(item.id);
      let entry = cards.get(item.id);
      if (!entry || entry.signature !== signature || entry.html !== html) {
        const node = renderCard(item, colors);
        if (entry) {
          entry.node.replaceWith(node);
        }

        entry = { node, signature, html };
        cards.set(item.id, entry);
      }

      thread.append(entry.node);
      if (item.focused) {
        focused = entry.node;
      }
    }

    for (const [id, entry] of cards) {
      if (!wanted.has(id)) {
        entry.node.remove();
        cards.delete(id);
      }
    }

    // A conversation opens on the message selected in the list, older messages above it.
    if (message.fresh && focused) {
      focused.scrollIntoView({ block: 'start' });
    }
  };

  // Links never navigate here: the application shows the real address and asks first. A message of a
  // conversation lives in a closed shadow root, which hides its nodes from the page: its clicks are
  // watched on the root itself.
  const linkOf = (event) => {
    for (const node of event.composedPath()) {
      if (node instanceof Element && node.matches('a[href]')) {
        return node;
      }
    }

    return null;
  };
  const onLinkClick = (event) => {
    const link = linkOf(event);
    if (link) {
      event.preventDefault();
      const href = link.getAttribute('href') || '';
      if (!href.startsWith('#')) {
        post({ type: 'link', href: link.href });
      }
    }
  };
  const onLinkAuxClick = (event) => {
    if (linkOf(event)) {
      event.preventDefault();
    }
  };
  const watchLinks = (root) => {
    root.addEventListener('click', onLinkClick, true);
    root.addEventListener('auxclick', onLinkAuxClick, true);
  };
  watchLinks(document);
  document.addEventListener('dragstart', (event) => event.preventDefault(), true);

  // Shortcuts of the application (archive, delete, reply…), except what scrolling the page, selecting
  // and copying text need, and Enter on a control of the page (a card, a button).
  const pageKeys = ['ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'PageUp', 'PageDown', 'Home', 'End', ' ', 'Shift', 'Control', 'Alt', 'Meta', 'Tab'];
  document.addEventListener('keydown', (event) => {
    const key = event.key;
    const ctrl = event.ctrlKey || event.metaKey;
    if (ctrl && ['a', 'c', 'A', 'C', 'Insert'].includes(key)) {
      return;
    }

    if (pageKeys.includes(key)) {
      return;
    }

    if (key === 'Enter' && event.target instanceof Element && event.target.closest('button, [role="button"]')) {
      return;
    }

    event.preventDefault();
    post({ type: 'key', key, ctrl, shift: event.shiftKey, alt: event.altKey });
  }, true);

  if (host) {
    host.addEventListener('message', (event) => {
      let message;
      try {
        message = JSON.parse(event.data);
      } catch {
        return;
      }

      if (message && message.type === 'show' && (typeof message.html === 'string' || typeof message.text === 'string')) {
        show(message);
      } else if (message && message.type === 'thread' && message.model && Array.isArray(message.model.items)) {
        showThread(message);
      }
    });
  }

  post({ type: 'ready' });
})();
