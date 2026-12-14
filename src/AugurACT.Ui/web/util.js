'use strict';

// Small helpers shared by the page and the mechanic files. Log text holds player names and chat, so
// everything from it is written with textContent (make's text argument does that).
window.AugurUtil = (() => {
  function make(tag, className, text) {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text != null) node.textContent = text;
    return node;
  }

  function time(epoch) {
    return new Date(epoch * 1000).toLocaleTimeString(undefined, { hour12: false });
  }

  function clock(seconds) {
    const sign = seconds < 0 ? '-' : '';
    const s = Math.abs(Math.round(seconds));
    return `${sign}${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
  }

  function damage(value) {
    for (const [scale, suffix] of [[1e15, 'Q'], [1e12, 'T'], [1e9, 'B'], [1e6, 'M'], [1e3, 'K']]) {
      if (value >= scale) return `${(value / scale).toFixed(1)}${suffix}`;
    }
    return String(Math.round(value));
  }

  function fmtSeconds(value) {
    return value == null ? '-' : `${Math.round(value * 10) / 10} s`;
  }

  function median(values) {
    const sorted = values.filter((v) => v != null).sort((a, b) => a - b);
    if (!sorted.length) return null;
    const mid = Math.floor(sorted.length / 2);
    return sorted.length % 2 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
  }

  function plural(n, word) {
    return `${n} ${word}${n === 1 ? '' : 's'}`;
  }

  function escapeRegex(text) {
    return text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  }

  // Fills a detail list with log lines; classify(text) gives each line's class. With the fight's start, each
  // line's time is followed by the time into the fight: "22:53:09 (0:11)".
  function fillLines(list, lines, classify, start) {
    list.replaceChildren();
    for (const line of lines || []) {
      const li = make('li', classify ? classify(line.text) : null);
      const at = make('time', null, time(line.at));
      if (start != null) at.appendChild(make('span', 'elapsed', ` (${clock(line.at - start)})`));
      li.append(at, document.createTextNode(line.text));
      list.appendChild(li);
    }
  }

  // Small up / down arrows, stacked, for moving an entry of a list the user orders. move(offset) gets -1 or 1;
  // an arrow that would move past either end is disabled.
  function orderButtons(index, count, move, what) {
    const box = make('span', 'order');
    for (const [offset, glyph, label] of [[-1, '\u25B2', 'up'], [1, '\u25BC', 'down']]) {
      const button = make('button', null, glyph);
      button.type = 'button';
      button.title = `Move ${what} ${label}`;
      button.setAttribute('aria-label', button.title);
      button.disabled = index + offset < 0 || index + offset >= count;
      button.addEventListener('click', (event) => {
        event.stopPropagation();
        move(offset);
      });
      box.appendChild(button);
    }
    return box;
  }

  // Every remove on the page is a small red cross at the very end of its row (removeCell). title says what it
  // removes.
  function removeButton(title, run) {
    const button = make('button', 'remove-x', '\u00D7');
    button.type = 'button';
    button.title = title;
    button.setAttribute('aria-label', title);
    button.addEventListener('click', (event) => {
      event.stopPropagation();
      run();
    });
    return button;
  }

  // A row's last cell, holding its remove cross when given one; empty keeps the columns lined up.
  function removeCell(row, title, run) {
    const cell = row.insertCell();
    cell.className = 'remove-cell';
    if (run) cell.appendChild(removeButton(title, run));
    return cell;
  }

  // Recorded encounters (in the encounters data) in the fight's zone whose bosses appear in it, best first. The
  // fight's names are ACT's title and, once analyzed, the NPCs in its summary.
  function matchRecords(encounter, summary) {
    const records = window.AugurPage.ctx?.getData()?.encounters || [];
    const zone = (encounter.zone || '').toLowerCase();
    const names = new Set((encounter.title || '').toLowerCase().split(', '));
    for (const c of summary?.barrages || []) names.add(c.npc.toLowerCase());
    for (const g of summary?.eventTexts || []) for (const o of g.occurrences) if (o.npc) names.add(o.npc.toLowerCase());
    return records
      .filter((r) => r.zone.toLowerCase() === zone)
      .map((r) => ({ record: r, hits: r.bosses.filter((b) => names.has(b.name.toLowerCase())).length }))
      .filter((m) => m.hits > 0)
      .sort((a, b) => (b.hits === b.record.bosses.length) - (a.hits === a.record.bosses.length) || b.hits - a.hits)
      .map((m) => m.record);
  }

  return { make, time, clock, damage, fmtSeconds, median, plural, escapeRegex, fillLines, orderButtons, removeCell, matchRecords };
})();
