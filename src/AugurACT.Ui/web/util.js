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
  // Up / down arrows that order a list by hand, one place at a time: move(offset). With drag, a grab bar before
  // them drags the item to its place instead (dragToOrder); the arrows stay as the keyboard's way.
  function orderButtons(index, count, move, what, drag = null) {
    const controls = make('span', 'order-controls');
    if (drag) controls.appendChild(dragHandle(index, move, what, drag));
    const box = make('span', 'order');
    // Triangles drawn in CSS, centred in their buttons (a text glyph sat off its button).
    for (const [offset, label] of [[-1, 'up'], [1, 'down']]) {
      const button = make('button', `order-${label}`);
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
    controls.appendChild(box);
    return controls;
  }

  // ---- dragging to order ----
  //
  // drag: { units() -> the list's items in order, each an array of its elements (a row and the rows under it);
  //         drops() -> other places it may be dropped, [{ el, drop() }] (optional) }.
  // While dragging, the item follows the pointer, the others shift to make room and a highlighted slot shows where
  // it will land. Over another drop place, that place is highlighted instead. Anywhere else the item turns
  // faint, and letting go there (or Escape) puts it back. Only the item's own list is a place to reorder in.
  function dragHandle(index, move, what, drag) {
    const handle = make('span', 'drag-handle');
    handle.title = `Drag to move ${what}`;
    handle.setAttribute('aria-hidden', 'true'); // the arrows are the keyboard's way
    handle.addEventListener('click', (event) => event.stopPropagation());
    handle.addEventListener('pointerdown', (event) => {
      if (event.button !== 0) return;
      event.preventDefault();
      event.stopPropagation();
      dragToOrder(handle, event, index, move, drag);
    });
    return handle;
  }

  const pageY = (rect) => rect.top + window.scrollY;

  // The page rectangle of an item: its visible elements, top to bottom.
  function extent(els) {
    const rects = els.map((el) => el.getBoundingClientRect()).filter((r) => r.height > 0);
    if (!rects.length) return null;
    return {
      top: Math.min(...rects.map(pageY)),
      bottom: Math.max(...rects.map((r) => r.bottom + window.scrollY)),
      left: Math.min(...rects.map((r) => r.left)),
      right: Math.max(...rects.map((r) => r.right)),
    };
  }

  function dragToOrder(handle, start, index, move, drag) {
    const units = drag.units();
    const boxes = units.map(extent);
    const me = boxes[index];
    if (!me) return;
    const height = me.bottom - me.top;
    // The space between items (folders have margins; rows have none).
    const gap = boxes.length > 1 ? Math.max(0, boxes[1].top - boxes[0].bottom) : 0;
    const slot = height + gap;
    const area = {
      top: Math.min(...boxes.map((b) => b.top)) - 16,
      bottom: Math.max(...boxes.map((b) => b.bottom)) + 16,
      left: Math.min(...boxes.map((b) => b.left)) - 24,
      right: Math.max(...boxes.map((b) => b.right)) + 24,
    };
    const startY = start.pageY;
    const drops = drag.drops?.() || [];
    const mine = units[index];
    const marker = make('div', 'drag-slot');
    document.body.appendChild(marker);
    document.body.classList.add('dragging-now');
    for (const el of mine) el.classList.add('drag-item');
    // The others glide aside; the dragged one follows the pointer without delay.
    units.forEach((unit, i) => { if (i !== index) for (const el of unit) el.classList.add('drag-shifting'); });
    let to = index;
    let dropTarget = null;
    let lastEvent = start;
    let scroller = 0;

    const shift = (els, y) => { for (const el of els) el.style.transform = y ? `translateY(${y}px)` : ''; };

    function update(event) {
      lastEvent = event;
      const dy = event.pageY - startY;
      shift(mine, dy);
      const x = event.clientX;
      const y = event.pageY;
      const inside = y >= area.top && y <= area.bottom && x >= area.left && x <= area.right;
      dropTarget = inside ? null : drops.find((d) => {
        const r = d.el.getBoundingClientRect();
        return x >= r.left && x <= r.right && event.clientY >= r.top && event.clientY <= r.bottom;
      }) || null;
      for (const d of drops) d.el.classList.toggle('drop-target', d === dropTarget);
      for (const el of mine) el.classList.toggle('drag-out', !inside && !dropTarget);
      if (!inside) {
        to = index;
        units.forEach((unit, i) => { if (i !== index) shift(unit, 0); });
        marker.hidden = true;
        return;
      }
      // Where the pointer is among the others' middles: a tall item (an open folder) held by its head can still
      // go first.
      to = boxes.filter((b, i) => i !== index && (b.top + b.bottom) / 2 < y).length;
      units.forEach((unit, i) => {
        if (i === index) return;
        shift(unit, i > index && i <= to ? -slot : i < index && i >= to ? slot : 0);
      });
      const landing = to === index ? me.top : to > index ? boxes[to].bottom - height : boxes[to].top;
      // Alone in its list (a zone), there's no place to show: it can only go to another drop place.
      if (units.length < 2) {
        marker.hidden = true;
        return;
      }
      Object.assign(marker.style, {
        top: `${landing}px`,
        left: `${me.left + window.scrollX}px`,
        width: `${me.right - me.left}px`,
        height: `${height}px`,
      });
      marker.hidden = false;
    }

    // Scrolls when the pointer is near the window's top or bottom, so long lists can be crossed.
    function autoScroll() {
      const edge = 40;
      const y = lastEvent.clientY;
      const speed = y < edge ? -(edge - y) / 2 : y > window.innerHeight - edge ? (y - window.innerHeight + edge) / 2 : 0;
      if (speed) {
        window.scrollBy(0, speed);
        update({ pageY: lastEvent.clientY + window.scrollY, clientX: lastEvent.clientX, clientY: lastEvent.clientY });
      }
      scroller = requestAnimationFrame(autoScroll);
    }
    scroller = requestAnimationFrame(autoScroll);

    function finish(commit) {
      cancelAnimationFrame(scroller);
      handle.removeEventListener('pointermove', update);
      handle.removeEventListener('pointerup', onUp);
      handle.removeEventListener('pointercancel', onCancel);
      document.removeEventListener('keydown', onKey, true);
      marker.remove();
      document.body.classList.remove('dragging-now');
      for (const d of drops) d.el.classList.remove('drop-target');
      const done = () => {
        for (const unit of units) {
          for (const el of unit) {
            el.classList.remove('drag-item', 'drag-out', 'drag-shifting');
            el.style.transform = '';
          }
        }
      };
      if (commit && dropTarget) {
        done();
        dropTarget.drop();
      } else if (commit && to !== index) {
        // Shown in its new place until the list is drawn again from the saved data.
        const landing = to > index ? boxes[to].bottom - height : boxes[to].top;
        for (const el of mine) el.classList.remove('drag-out');
        shift(mine, landing - me.top);
        move(to - index);
        setTimeout(done, 3000);
      } else {
        // Back where it was.
        for (const el of mine) el.classList.add('drag-shifting');
        shift(mine, 0);
        units.forEach((unit) => shift(unit, 0));
        setTimeout(done, 200);
      }
    }
    const onUp = () => finish(true);
    const onCancel = () => finish(false);
    const onKey = (event) => {
      if (event.key !== 'Escape') return;
      event.preventDefault();
      event.stopPropagation();
      handle.releasePointerCapture?.(start.pointerId);
      finish(false);
    };

    handle.setPointerCapture?.(start.pointerId);
    handle.addEventListener('pointermove', update);
    handle.addEventListener('pointerup', onUp);
    handle.addEventListener('pointercancel', onCancel);
    document.addEventListener('keydown', onKey, true);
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

  // Untold dungeon zones carry their stage band: "Zone [Untold Heroic] (Stages 6-10)". The format is Core's
  // (UntoldStages), sent in the page config as untoldBands, so the page never keeps its own copy. baseZone is the
  // zone as ACT and the game name it (for trigger categories); a zone without a band is the base every band
  // inherits from, so bandOf (the band's label, like "Stages 6-10") names it "base", and bandFirst gives it 0.
  let bandRules = null;
  function bands() {
    const config = window.AugurPage?.config?.untoldBands;
    if (!config) return null;
    if (bandRules?.config !== config) {
      bandRules = { config, band: new RegExp(config.bandPattern), untold: new RegExp(config.untoldPattern) };
    }
    return bandRules;
  }
  const readBand = (zone) => (bands() ? (zone || '').match(bands().band)?.groups : null) || null;
  const baseZone = (zone) => readBand(zone)?.zone ?? (zone || '');
  const bandFirst = (zone) => Number(readBand(zone)?.first || 0);
  const bandOf = (zone) => (readBand(zone) ? zone.slice(baseZone(zone).length + 2, -1) : 'base');
  const isUntold = (zone) => !!bands()?.untold.test(zone || '');

  // The zone with the band a stage is in, for bands of width stages (UntoldStages.WithBand).
  function withBand(zone, stage, width) {
    const { rangeLabel, singleLabel } = bands().config;
    const first = Math.floor((Math.max(stage, 1) - 1) / width) * width + 1;
    const label = (width === 1 ? singleLabel : rangeLabel).replace('{first}', first).replace('{last}', first + width - 1);
    return `${zone} (${label})`;
  }

  // Recorded encounters (in the encounters data) in the fight's zone whose bosses appear in it, best first. The
  // fight's names are ACT's title and, once analyzed, the NPCs in its summary. Unless exact, an Untold fight whose
  // band has none of them falls back as inheritance does (EncounterInheritance): the nearest earlier band, then
  // the base.
  function matchRecords(encounter, summary, { exact = false } = {}) {
    const zone = encounter.zone || '';
    const own = matchIn(zone, encounter, summary);
    const first = bandFirst(zone);
    if (own.length || exact || !first) return own;
    const base = baseZone(zone).toLowerCase();
    const records = window.AugurPage.ctx?.getData()?.encounters || [];
    const earlier = [...new Set(records.map((r) => r.zone))]
      .filter((z) => baseZone(z).toLowerCase() === base && bandFirst(z) < first)
      .sort((a, b) => bandFirst(b) - bandFirst(a));
    for (const z of earlier) {
      const found = matchIn(z, encounter, summary);
      if (found.length) return found;
    }
    return [];
  }

  function matchIn(zoneName, encounter, summary) {
    const records = window.AugurPage.ctx?.getData()?.encounters || [];
    const zone = (zoneName || '').toLowerCase();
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

  return { make, time, clock, damage, fmtSeconds, median, plural, escapeRegex, fillLines, orderButtons, dragHandle, removeCell, matchRecords, baseZone, bandOf, isUntold, withBand };
})();
