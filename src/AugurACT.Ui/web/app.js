'use strict';

// The page: the encounter list, its expanded detail (timeline, filter, legend, side panels, sections), the update
// dialog and the encounters data tab. Nothing here is about one mechanic or feature: columns, panels, marks,
// legend entries and detail text come from the mechanics in web/mechanics/ (AugurTimeline.mechanics); extra
// tabs and encounters data sections come from the features registered with AugurPage (web/page.js).
//
// Encounters come from the plugin (ACT's encounter list, each analyzed on request into an EncounterSummary)
// or, in the page the CLI writes, from an inline "timeline-report" whose fights carry the same summary.
//
// Log text holds player names and chat, so everything from it is written with textContent.

const { make, damage, plural, removeCell, orderButtons, dragHandle, bandOf, isUntold, withBand } = window.AugurUtil;
const mechanics = window.AugurTimeline.mechanics;
const host = window.chrome?.webview;
const encounters = new Map(); // id -> encounter
const rows = document.querySelector('#encounters tbody');
const rowEncounters = new WeakMap(); // row -> encounter
let expanded = null; // { encounter, row, detailRow, detail, timeline }
const panelOpen = new Map(); // panel name -> open; kept while switching encounters
const markerShown = new Map(); // mechanic key -> marks shown; kept while switching encounters
let encounterData = null;
let pendingUpdate = null; // encounter the update dialog is open for

const $ = (id) => document.getElementById(id);

// ---- formatting ----

function when(epoch) {
  const d = new Date(epoch * 1000);
  return `${d.toLocaleDateString(undefined, { month: 'short', day: 'numeric' })} ${d.toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' })}`;
}

function duration(seconds) {
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
}

// action, when given, is [label, run]: a button after the text (like "Revert import").
function notice(text, isError, action = null) {
  const box = $('notice');
  box.textContent = text;
  if (action && text) {
    const [label, run] = action;
    const button = make('button', 'notice-action', label);
    button.type = 'button';
    button.addEventListener('click', () => {
      button.disabled = true;
      run();
    });
    box.append(' ', button);
  }
  box.classList.toggle('error', !!isError);
  box.hidden = !text;
}

function send(message) {
  host?.postMessage(message);
}

const features = window.AugurPage.features;
window.AugurPage.ctx = { send, host: !!host, getData: () => encounterData };

// ---- encounter list ----

const FIXED_COLUMNS = 4; // encounter, zone, when, length
const columns = mechanics.flatMap((m) => m.columns || []);
const COLUMNS = FIXED_COLUMNS + columns.length + 1; // and the host-only action

// The mechanics' count columns go between the fixed ones and the action button.
function buildHeader() {
  const action = document.querySelector('#encounters thead th.host-only');
  for (const column of columns) action.before(make('th', 'num', column.header));
}

// Timeline origin and end: ACT's start and end, widened to any mechanic event before or after them.
function span(encounter) {
  let start = encounter.start || encounter.summary?.startEpoch || 0;
  let end = encounter.end || encounter.summary?.endEpoch || start;
  if (encounter.summary) {
    for (const t of mechanics.flatMap((m) => (m.times ? m.times(encounter.summary) : []))) {
      if (!start || t < start) start = t;
      end = Math.max(end, t);
    }
  }
  return { start, end };
}

function fightOf(encounter) {
  const { start, end } = span(encounter);
  return { title: encounter.title, start, end, summary: encounter.summary };
}

function upsert(info, prepend) {
  const existing = encounters.get(info.id);
  if (existing) {
    Object.assign(existing, info);
    fillRow(existing);
    return existing;
  }

  const encounter = { ...info, summary: null, state: 'pending' };
  encounters.set(encounter.id, encounter);

  const row = document.createElement('tr');
  row.className = 'encounter';
  row.tabIndex = 0;
  row.setAttribute('aria-expanded', 'false');
  for (let i = 0; i < COLUMNS; i++) row.appendChild(document.createElement('td'));
  row.cells[3].className = 'num';
  columns.forEach((column, i) => { row.cells[FIXED_COLUMNS + i].className = `num ${column.className || ''}`.trim(); });
  const action = row.cells[COLUMNS - 1];
  action.className = 'host-only action';
  action.hidden = !host;

  if (host) {
    // "Add +" or "View encounter →", whichever fits; fillRow sets it.
    const button = make('button', 'data-action');
    button.type = 'button';
    button.addEventListener('click', (event) => {
      event.stopPropagation();
      const record = recordOf(encounter);
      if (record) viewRecord(record);
      else openUpdate(encounter);
    });
    action.appendChild(button);
  }

  row.addEventListener('click', () => toggle(encounter));
  row.addEventListener('keydown', (event) => {
    if (event.key === 'Enter' || event.key === ' ') {
      event.preventDefault();
      toggle(encounter);
    }
  });

  encounter.row = row;
  rowEncounters.set(row, encounter);
  if (prepend) rows.prepend(row);
  else rows.appendChild(row);
  fillRow(encounter);

  $('encounters').hidden = false;
  $('empty').hidden = true;
  return encounter;
}

function fillRow(encounter) {
  const { row, summary } = encounter;
  const { start, end } = span(encounter);
  const waiting = encounter.state === 'pending' ? '…' : encounter.state === 'error' ? '?' : '';
  const cells = [
    encounter.title,
    zoneText(encounter),
    start ? when(start) : '',
    start && end > start ? duration(end - start) : '',
    ...columns.map((column) => (summary ? column.value(summary) || '' : waiting)),
  ];
  cells.forEach((text, i) => { row.cells[i].textContent = text; });
  paintSearch(encounter);
  row.cells[0].title = encounter.title;
  row.cells[1].title = zoneText(encounter);
  row.classList.toggle('pending', encounter.state === 'pending');
  row.title = encounter.state === 'error' ? `${encounter.error} Click to try again.` : encounter.source || '';
  fillAction(encounter);
}

// The zone cell: the zone (for an Untold dungeon, with its stage band) and the stage the fight was at.
const zoneText = (encounter) => [encounter.zone, encounter.stage && `stage ${encounter.stage}`].filter(Boolean).join(' · ');

// ---- search ----

// Finds fights by encounter (mob) or zone name; event texts aren't searched. Ctrl+F goes to the box; Enter, F3 or
// Ctrl+F again moves to the next match, with Shift to the previous. Every match is tinted; the current one is
// outlined and scrolled to.
let searchCurrent = null; // the encounter of the current match

const searchQuery = () => $('search').value.trim().toLowerCase();
const searchFields = (encounter) => [encounter.title || '', zoneText(encounter)];
const isMatch = (encounter, query) => !!query && searchFields(encounter).some((text) => text.toLowerCase().includes(query));

// The matching fights, in table order.
function searchMatches(query = searchQuery()) {
  if (!query) return [];
  return [...rows.children].map((row) => rowEncounters.get(row)).filter((e) => e && isMatch(e, query));
}

// The encounter and zone cells, with the query marked in them, and the row's match state.
function paintSearch(encounter, query = searchQuery()) {
  const { row } = encounter;
  searchFields(encounter).forEach((text, i) => {
    const cell = row.cells[i];
    const at = query ? text.toLowerCase().indexOf(query) : -1;
    if (at < 0) {
      if (cell.firstElementChild || cell.textContent !== text) cell.textContent = text;
      return;
    }
    cell.replaceChildren(text.slice(0, at), make('mark', null, text.slice(at, at + query.length)), text.slice(at + query.length));
  });
  row.classList.toggle('search-current', !!query && encounter === searchCurrent);
  scheduleSearchStatus();
}

let statusQueued = false;
function scheduleSearchStatus() {
  if (statusQueued) return;
  statusQueued = true;
  queueMicrotask(() => {
    statusQueued = false;
    const query = searchQuery();
    const matches = searchMatches(query);
    const at = matches.indexOf(searchCurrent);
    $('search-status').textContent = !query ? ''
      : !matches.length ? 'No matches'
        : at < 0 ? `${matches.length} ${matches.length === 1 ? 'match' : 'matches'}`
          : `${at + 1} of ${matches.length}`;
  });
}

// Moves the current match by step (1 next, -1 previous, 0 stays on it while it still matches), wrapping around.
function searchStep(step) {
  const query = searchQuery();
  const matches = searchMatches(query);
  const previous = searchCurrent;
  const at = matches.indexOf(searchCurrent);
  if (!matches.length) searchCurrent = null;
  else if (at < 0) searchCurrent = step < 0 ? matches[matches.length - 1] : matches[0];
  else searchCurrent = matches[(at + step + matches.length) % matches.length];
  for (const encounter of encounters.values()) paintSearch(encounter, query);
  scheduleSearchStatus();
  if (searchCurrent && (searchCurrent !== previous || step)) searchCurrent.row.scrollIntoView({ block: 'center' });
}

$('search').addEventListener('input', () => searchStep(0));
$('search').addEventListener('keydown', (event) => {
  if (event.key === 'Enter') {
    event.preventDefault();
    searchStep(event.shiftKey ? -1 : 1);
  } else if (event.key === 'Escape') {
    event.preventDefault();
    if ($('search').value) {
      $('search').value = '';
      searchStep(0);
    } else {
      $('search').blur();
    }
  }
});

document.addEventListener('keydown', (event) => {
  if ($('encounters-view').hidden || document.querySelector('dialog[open]')) return;
  const box = $('search');
  if ((event.ctrlKey || event.metaKey) && !event.altKey && event.key.toLowerCase() === 'f') {
    event.preventDefault();
    if (document.activeElement === box && box.value.trim()) {
      searchStep(event.shiftKey ? -1 : 1);
    } else {
      box.focus();
      box.select();
    }
  } else if (event.key === 'F3' && searchQuery()) {
    event.preventDefault();
    searchStep(event.shiftKey ? -1 : 1);
  }
});

// The recorded encounter this fight is, if the encounters data has it. Exact: an Untold fight whose band doesn't
// have it yet offers "Add +", even when the base or an earlier band has its bosses.
function recordOf(encounter) {
  return window.AugurUtil.matchRecords(encounter, encounter.summary, { exact: true })[0] || null;
}

// Also run when the encounters data changes. Left alone while an add is saving.
function fillAction(encounter) {
  const button = encounter.row.querySelector('.data-action');
  if (!button || encounter.adding) return;
  const record = recordOf(encounter);
  button.disabled = false;
  button.classList.toggle('recorded', !!record);
  button.textContent = record ? 'View encounter →' : 'Add +';
  button.title = record
    ? `Show ${record.name} on the Encounters data tab`
    : 'Add this fight’s encounter to the encounters data, choosing its main NPC';
}

// ---- encounter detail ----

function toggle(encounter) {
  if (expanded?.encounter === encounter) {
    collapse();
    return;
  }
  collapse();

  const detailRow = document.createElement('tr');
  detailRow.className = 'detail-row';
  const cell = detailRow.insertCell();
  cell.colSpan = host ? COLUMNS : COLUMNS - 1;
  cell.appendChild($('detail-template').content.cloneNode(true));
  encounter.row.after(detailRow);
  encounter.row.classList.add('expanded');
  encounter.row.setAttribute('aria-expanded', 'true');

  const detail = cell.querySelector('.enc-detail');
  detail.querySelector('.reset-zoom').addEventListener('click', () => expanded?.timeline?.reset());
  buildFilter(detail);
  buildLegend(detail);
  buildPanels(detail);
  buildSections(detail);

  expanded = { encounter, row: encounter.row, detailRow, detail, timeline: null };
  renderDetail();

  // Background analysis may not have reached this one yet, or it failed; ask for it now.
  if (encounter.state !== 'done' && host) {
    encounter.state = 'pending';
    renderDetail();
    send({ type: 'analyze', id: encounter.id });
  }
}

function collapse() {
  if (!expanded) return;
  expanded.timeline?.dispose();
  expanded.detailRow.remove();
  expanded.row.classList.remove('expanded');
  expanded.row.setAttribute('aria-expanded', 'false');
  expanded = null;
}

function renderDetail() {
  if (!expanded) return;
  const { encounter, detail } = expanded;
  const message = detail.querySelector('.detail-message');
  const timelineHost = detail.querySelector('.timeline');
  const extras = [detail.querySelector('.marker-filter'), detail.querySelector('.legend')];
  const { summary } = encounter;

  expanded.timeline?.dispose();
  expanded.timeline = null;
  detail.querySelector('.cast-detail').hidden = true;
  renderPanels(detail, summary);
  renderSections();

  const fail = (text) => {
    message.textContent = text;
    message.hidden = false;
    timelineHost.hidden = true;
    for (const node of extras) node.hidden = true;
  };
  if (encounter.state === 'error') return fail(encounter.error);
  if (!summary) return fail('Analyzing this encounter…');
  const fight = fightOf(encounter);
  const lanes = window.AugurTimeline.lanesOf(summary);
  if (!lanes.tops.length && !lanes.npcs.length && !lanes.players.length) return fail('Nothing to show for this encounter.');

  message.hidden = true;
  timelineHost.hidden = false;
  for (const node of extras) node.hidden = false;
  expanded.timeline = window.AugurTimeline.create(timelineHost, fight, (mechanic, item) => showItem(detail, mechanic, item, fight), isShown);
}

function showItem(detail, mechanic, item, fight) {
  const box = detail.querySelector('.cast-detail');
  // A second click on the selected mark clears it.
  if (!item) {
    box.hidden = true;
    box.shownItem = null;
    return;
  }
  box.hidden = false;
  box.shownItem = item;
  mechanic.showDetail({
    title: box.querySelector('.cast-title'),
    summary: box.querySelector('.cast-summary'),
    lines: box.querySelector('.cast-lines'),
  }, item, fight);
}

// ---- timeline filter and legend ----

function isShown(key) {
  return markerShown.get(key) ?? true;
}

// One switch per mechanic, turning all its marks on or off together.
function buildFilter(detail) {
  const filter = detail.querySelector('.marker-filter');
  for (const mechanic of mechanics) {
    if (!mechanic.draw) continue;
    const label = make('label', 'marker-option');
    label.dataset.marker = mechanic.key;
    const box = document.createElement('input');
    box.type = 'checkbox';
    box.checked = isShown(mechanic.key);
    box.addEventListener('change', () => {
      markerShown.set(mechanic.key, box.checked);
      expanded?.timeline?.refresh();
    });
    label.append(box, make('i', mechanic.swatch), make('span', null, mechanic.label));
    filter.appendChild(label);
  }
}

function buildLegend(detail) {
  const legend = detail.querySelector('.legend');
  for (const entry of mechanics.flatMap((m) => m.legend || [])) {
    const item = make('span');
    item.append(make('i', entry.swatch), document.createTextNode(entry.label));
    legend.appendChild(item);
  }
}

// ---- side panels: one folding panel per mechanic ----

function buildPanels(detail) {
  const side = detail.querySelector('.side');
  for (const mechanic of mechanics) {
    if (!mechanic.panel) continue;
    const panel = make('section', 'side-panel');
    panel.dataset.panel = mechanic.key;
    const heading = make('h3');
    const toggleButton = make('button', 'side-toggle', mechanic.panel.title);
    toggleButton.type = 'button';
    toggleButton.addEventListener('click', () => {
      panelOpen.set(mechanic.key, !(panelOpen.get(mechanic.key) ?? true));
      applyPanel(panel);
    });
    heading.appendChild(toggleButton);
    panel.append(heading, make('div', 'side-body'));
    side.appendChild(panel);
    applyPanel(panel);
  }
}

function applyPanel(panel) {
  const open = panelOpen.get(panel.dataset.panel) ?? true;
  panel.classList.toggle('closed', !open);
  panel.querySelector('.side-toggle').setAttribute('aria-expanded', String(open));
}

function renderPanels(detail, summary) {
  for (const mechanic of mechanics) {
    if (!mechanic.panel) continue;
    const body = detail.querySelector(`.side-panel[data-panel="${mechanic.key}"] .side-body`);
    mechanic.panel.render(body, summary);
  }
}

// ---- sections under the timeline: lists a mechanic shows in full ----

function buildSections(detail) {
  const host = detail.querySelector('.sections');
  for (const mechanic of mechanics) {
    if (!mechanic.section) continue;
    const section = make('section', 'mech-section');
    section.dataset.section = mechanic.key;
    section.append(make('h3', null, mechanic.section.title), make('div', 'section-body'));
    host.appendChild(section);
  }
}

// Also run when the encounters data changes, since sections can show what's recorded.
function renderSections() {
  if (!expanded) return;
  const { encounter, detail } = expanded;
  const fight = fightOf(encounter);
  for (const mechanic of mechanics) {
    if (!mechanic.section) continue;
    const body = detail.querySelector(`.mech-section[data-section="${mechanic.key}"] .section-body`);
    mechanic.section.render(body, encounter.summary, {
      encounter,
      host: !!host,
      start: fight.start,
      // Redraws the timeline and the sections after a mechanic changed what it shows. Pass the item that
      // went away to clear its detail if it's the one shown.
      refresh(gone) {
        const box = expanded?.detail.querySelector('.cast-detail');
        if (gone && box?.shownItem === gone) {
          box.hidden = true;
          box.shownItem = null;
          expanded.timeline?.select(null);
        }
        expanded?.timeline?.refresh();
        renderSections();
      },
      // Selects an item on the timeline and shows its detail, as a click on its mark does; selecting the item
      // already selected clears it, also as a mark does.
      select(item) {
        if (!expanded?.timeline) return;
        if (expanded.timeline.selected() === item) item = null;
        expanded.timeline.select(item);
        showItem(expanded.detail, mechanic, item, fight);
        if (!item) return;
        expanded.detail.querySelector('.cast-detail').scrollIntoView({ block: 'nearest' });
      },
    });
  }
}

// ---- update dialog ----

const dialog = $('update-dialog');

function openUpdate(encounter) {
  pendingUpdate = encounter;
  $('update-source').textContent = [encounter.title, encounter.start && when(encounter.start), zoneText(encounter)].filter(Boolean).join(' · ');
  $('update-status').textContent = 'Loading this fight’s NPCs…';
  $('update-status').classList.remove('error');
  $('update-npcs').replaceChildren();
  $('update-preview').textContent = '';
  $('update-untold').hidden = true;
  $('update-save').disabled = true;
  $('update-add-to').disabled = true;
  // "Add to" a folder, beside the plain Add (which puts it in Unorganized), once there are folders.
  const folderList = encounterData?.folders || [];
  $('update-folder-row').hidden = !folderList.length;
  $('update-folder').replaceChildren(...folderList.map((f) => new Option(f, f)));
  dialog.showModal();
  send({ type: 'encounter-npcs', id: encounter.id });
}

function onEncounterNpcs(data) {
  if (!pendingUpdate || pendingUpdate.id !== data.id || !dialog.open) return;
  pendingUpdate.npcZone = data.zone;
  pendingUpdate.untold = data.untold || null;
  showUntoldChoice(data.untold);
  const status = $('update-status');
  if (data.error) {
    status.textContent = data.error;
    status.classList.add('error');
    return;
  }
  if (!data.npcs.length) {
    status.textContent = 'ACT found no enemy NPCs in this fight.';
    return;
  }
  status.textContent = '';

  // Default to the NPC ACT named the fight after; ACT titles can list several, comma-separated.
  const title = (pendingUpdate.title || '').toLowerCase();
  const titled = new Set([title, ...title.split(', ')]);
  const matches = data.npcs.filter((n) => titled.has(n.name.toLowerCase()));
  const chosen = new Set((matches.length ? matches : data.npcs.slice(0, 1)).map((n) => n.name));

  const list = $('update-npcs');
  list.replaceChildren();
  for (const npc of data.npcs) {
    const li = make('li');
    const label = make('label');
    const box = document.createElement('input');
    box.type = 'checkbox';
    box.value = npc.name;
    box.checked = chosen.has(npc.name);
    box.addEventListener('change', previewUpdate);
    label.append(box, make('span', 'name', npc.name));
    if (npc.damageTaken) label.append(make('span', 'muted', `${damage(npc.damageTaken)} taken`));
    li.appendChild(label);
    list.appendChild(li);
  }
  previewUpdate();
  list.querySelector('input:checked')?.focus();
}

// An Untold dungeon's fight goes to its stage band, or to the base every band inherits from. The first time a
// dungeon is added, its stages per band are asked too (the plugin's settings keep them). Without a stage from the
// log, only the base is possible.
const widthLimits = () => window.AugurPage.config.untoldBands; // { defaultWidth, maxWidth }

function showUntoldChoice(untold) {
  $('update-untold').hidden = !untold;
  if (!untold) return;
  $('update-width-row').hidden = untold.bandWidth != null;
  $('update-width-zone').textContent = untold.baseZone;
  $('update-width').max = String(widthLimits().maxWidth);
  $('update-width').value = String(untold.bandWidth ?? widthLimits().defaultWidth);
  $('update-where-band').disabled = !untold.stage;
  $('update-where-band').checked = !!untold.stage;
  $('update-where-base').checked = !untold.stage;
}

// Stages per band from the dialog, or null when what's typed isn't a whole number in range.
function chosenWidth(encounter = pendingUpdate) {
  const untold = encounter?.untold;
  if (!untold) return null;
  if (untold.bandWidth != null) return untold.bandWidth;
  const value = Number($('update-width').value);
  return Number.isInteger(value) && value >= 1 && value <= widthLimits().maxWidth ? value : null;
}

// True when an Untold fight goes to the base: chosen, or the only choice without a stage from the log.
const toBase = (untold) => $('update-where-base').checked || !untold.stage;

// The zone the save goes to. For an Untold fight's band, only called once chosenWidth is valid.
function chosenZone(encounter = pendingUpdate) {
  const untold = encounter.untold;
  if (!untold) return encounter.npcZone || encounter.zone || '(unknown zone)';
  return toBase(untold) ? untold.baseZone : withBand(untold.baseZone, untold.stage, chosenWidth(encounter));
}

for (const id of ['update-width', 'update-where-band', 'update-where-base']) $(id).addEventListener('input', previewUpdate);

function chosenBosses() {
  return [...$('update-npcs').querySelectorAll('input:checked')].map((box) => box.value);
}

// Says which encounter the save will go to, so picking a different set of bosses is visible as a new entry.
function previewUpdate() {
  const bosses = chosenBosses();
  const all = $('update-npcs').querySelectorAll('input[type="checkbox"]').length;
  const untold = pendingUpdate.untold;
  const width = chosenWidth();
  if (untold) {
    $('update-band-label').textContent = !untold.stage
      ? 'Its stage band: no stage found in the log for this fight'
      : width
        ? `Its stage band: ${bandOf(withBand(untold.baseZone, untold.stage, width))} (this fight was stage ${untold.stage})`
        : `Its stage band (this fight was stage ${untold.stage})`;
  }
  const blocked = bosses.length === 0 || (untold && !width);
  $('update-save').disabled = blocked;
  $('update-add-to').disabled = blocked;
  const preview = $('update-preview');
  if (!bosses.length) {
    preview.textContent = 'Choose at least one main NPC.';
    return;
  }
  if (untold && !width) {
    preview.textContent = `Stages per band must be a whole number from 1 to ${widthLimits().maxWidth}.`;
    return;
  }
  const zone = chosenZone();
  const known = findRecord(zone, bosses);
  const name = [...bosses].sort((a, b) => a.localeCompare(b, undefined, { sensitivity: 'base' })).join(', ');
  const where = known
    ? `adds this fight to ${name}, already recorded`
    : `adds a new encounter, ${name}`;
  preview.textContent = `This ${where} in ${zone}, with ${plural(all - bosses.length, 'add')}.`;
}

function findRecord(zone, bosses) {
  const wanted = new Set(bosses.map((b) => b.toLowerCase()));
  return (encounterData?.encounters || []).find((e) => e.zone.toLowerCase() === zone.toLowerCase()
    && e.bosses.length === wanted.size
    && e.bosses.every((b) => wanted.has(b.name.toLowerCase())));
}

// Handled on submit, not on "close": close fires later, possibly after the dialog was opened for another fight.
dialog.querySelector('form').addEventListener('submit', (event) => {
  const encounter = pendingUpdate;
  pendingUpdate = null;
  const action = event.submitter?.value;
  if ((action !== 'save' && action !== 'add-to') || !encounter) return;
  const bosses = chosenBosses();
  if (!bosses.length || (encounter.untold && !chosenWidth(encounter))) {
    event.preventDefault();
    pendingUpdate = encounter;
    return;
  }
  const button = encounter.row.querySelector('.data-action');
  if (button) {
    button.disabled = true;
    button.textContent = 'Adding…';
  }
  encounter.adding = true;
  const untold = encounter.untold;
  send({
    type: 'update-encounter',
    id: encounter.id,
    bosses,
    folder: action === 'add-to' ? $('update-folder').value : null,
    ...(untold ? { base: toBase(untold), bandWidth: untold.bandWidth == null ? chosenWidth(encounter) : null } : {}),
  });
});

// ---- small popovers: a question and its buttons beside the control that asked ----

let openPop = null; // { wrap, box, anchor }; one at a time
// Shows nodes in a small panel beside anchor, inside wrap (which it's placed against). side is where: 'right' of
// it, or 'left' for controls at the end of a row. Clicks inside never reach the row or section around it.
function popover(wrap, anchor, label, nodes, focus, side = 'right') {
  const again = openPop?.anchor === anchor;
  closePop();
  if (again) return;
  wrap.classList.add('pop-anchor');
  const box = make('div', `pop pop-${side}`);
  box.setAttribute('role', 'group');
  box.setAttribute('aria-label', label);
  box.append(...nodes);
  box.addEventListener('click', (event) => event.stopPropagation());
  box.addEventListener('keydown', (event) => {
    event.stopPropagation();
    if (event.key === 'Escape') closePop(true);
  });
  wrap.appendChild(box);
  // Kept inside the window: flipped to the other side when it would run off this one.
  const edge = 8;
  const rect = box.getBoundingClientRect();
  if (side === 'right' && rect.right > document.documentElement.clientWidth - edge) box.className = 'pop pop-left';
  else if (side === 'left' && rect.left < edge) box.className = 'pop pop-right';
  openPop = { wrap, box, anchor };
  (focus || box.querySelector('button, select, input'))?.focus();
}

function closePop(refocus = false) {
  if (!openPop) return;
  const { box, anchor } = openPop;
  openPop = null;
  box.remove();
  if (refocus) anchor.focus();
}

// A click anywhere else closes it (clicks inside stop before reaching here).
document.addEventListener('click', () => closePop());

function button(label, className, run, title) {
  const b = make('button', className, label);
  b.type = 'button';
  if (title) b.title = title;
  b.addEventListener('click', (event) => {
    event.stopPropagation();
    run(b);
  });
  return b;
}

// A question with buttons, as a popover: choices are [label, run, primary?]; Cancel is added last.
function ask(wrap, anchor, question, choices, side) {
  const buttons = choices.map(([label, run, primary]) => button(label, primary ? 'primary' : null, () => {
    closePop();
    run();
  }));
  popover(wrap, anchor, question, [make('span', null, question), ...buttons, button('Cancel', null, () => closePop(true))], buttons[0], side);
}

// ---- encounters data ----

// Mechanics that record a yes/no per NPC in the encounters data (EncounterStore's NpcRecord).
const dataFlags = mechanics.filter((m) => m.dataFlag).map((m) => m.dataFlag);

// A yes/no as a small box: a check for yes, a red cross for no. With edit(value), inside ACT, it's a button that
// asks first, beside it; without, it only shows. note is its tooltip when read-only.
function flagBox(value, label, edit = null, note = '') {
  const wrap = make('span', 'flag');
  const text = `${label}: ${value ? 'yes' : 'no'}`;
  const box = make(edit ? 'button' : 'span', `flag-box ${value ? 'yes' : 'no'}`, value ? '✓' : '✕');
  wrap.appendChild(box);
  if (!edit) {
    box.setAttribute('role', 'img');
    box.setAttribute('aria-label', text);
    box.title = note || text;
    return wrap;
  }
  box.type = 'button';
  box.title = `${text}. Click to change.`;
  box.setAttribute('aria-label', box.title);
  box.addEventListener('click', (event) => {
    event.stopPropagation(); // not the row's expand
    ask(wrap, box, `Change to ${value ? 'No' : 'Yes'}?`, [['Change', () => edit(!value), true]]);
  });
  return wrap;
}

// A "yes" from an earlier stage band. Flags only turn on, so it can't be changed here.
function inheritedFlagBox(label, from) {
  const box = flagBox(true, label, null, `${label}: yes in ${bandOf(from)}, inherited.`);
  box.classList.add('inherited');
  return box;
}

// Sets a mechanic's flag on one NPC of a recorded encounter.
function setFlag(record, npc, flag, value) {
  send({ type: 'set-npc-flag', zone: record.zone, name: record.name, npc: npc.name, flag: flag.field, value });
}

// Folders organize the encounters (EncounterFolders in Core): each record lists its places, folder names with ''
// for Unorganized. A record shows in each of its places; all of them are the same record.
const UNORGANIZED = '';
const placeName = (place) => (place === UNORGANIZED ? 'Unorganized' : place);
const recordKey = (record) => `${record.zone}|${record.name}`;
const openRecords = new Set(); // "place|zone|name" of expanded encounters, kept across re-renders
const closedSections = new Set(); // "folder" or "place|zone" of collapsed folders and zones
const recordRows = new Map(); // "zone|name" -> its first row, as last rendered
let renaming = null; // the folder being renamed
let creating = false; // the new folder field is shown

function folders() {
  return encounterData?.folders || [];
}

// Where a record is shown first: its first folder in the folders' order, else Unorganized.
function firstPlace(record) {
  return folders().find((f) => record.places.includes(f)) ?? UNORGANIZED;
}

// Shows a recorded encounter on the Encounters data tab: expanded, scrolled to and briefly highlighted.
function viewRecord(record) {
  const place = firstPlace(record);
  openRecords.add(`${place}|${recordKey(record)}`);
  closedSections.delete(`f|${place}`);
  closedSections.delete(`z|${place}|${record.zone.toLowerCase()}`);
  showTab('data');
  renderData();
  if (!recordRows.has(recordKey(record))) { // hidden by the filter
    $('data-filter').value = '';
    renderData();
  }
  const row = recordRows.get(recordKey(record));
  if (!row) return;
  row.scrollIntoView({ block: 'start' });
  row.focus({ preventScroll: true });
  row.classList.add('flash');
  setTimeout(() => row.classList.remove('flash'), 1600);
}

// A folding section: a head with a toggle (caret and title) and actions after it, and a body. key remembers
// whether it's collapsed.
function section(className, key, titleNodes, actions = []) {
  const block = make('div', `data-section ${className}`);
  const head = make('div', 'section-head');
  const toggle = make('button', 'section-toggle');
  toggle.type = 'button';
  toggle.append(make('span', 'caret'), ...titleNodes);
  const body = make('div', 'section-body');
  const apply = () => {
    const open = !closedSections.has(key);
    body.hidden = !open;
    block.classList.toggle('closed', !open);
    toggle.setAttribute('aria-expanded', String(open));
  };
  toggle.addEventListener('click', () => {
    if (closedSections.has(key)) closedSections.delete(key);
    else closedSections.add(key);
    apply();
  });
  head.append(toggle, ...actions);
  block.append(head, body);
  apply();
  return { block, head, body };
}

// The Move / Copy popover: to which other place, for one encounter (record) or a zone's encounters in place.
function placeButton(place, zone, record) {
  const wrap = make('span', 'place');
  const what = record ? record.name : `${zone}'s encounters here`;
  const anchor = button('Move / Copy', 'place-button', () => {
    const select = make('select');
    select.setAttribute('aria-label', 'To');
    for (const to of [...folders(), UNORGANIZED]) {
      if (to === place) continue;
      const has = record?.places.includes(to);
      select.appendChild(new Option(`${placeName(to)}${has ? ' (has it)' : ''}`, to));
    }
    const go = (copy) => {
      closePop();
      send({ type: 'place-encounter', zone, name: record?.name, from: place, to: select.value, copy });
    };
    const move = button('Move', 'primary', () => go(false), `Put ${what} in the chosen place, and take it out of ${placeName(place)}`);
    const copy = button('Copy', null, () => go(true), `Put ${what} in the chosen place too, leaving it in ${placeName(place)}`);
    // Both buttons sit at the right end of their row or head, so it opens to their left.
    popover(wrap, anchor, `Move or copy ${what}`, [make('span', null, 'To'), select, move, copy, button('Cancel', null, () => closePop(true))], select, 'left');
  }, record ? `Move or copy ${record.name} to a folder` : `Move or copy all of ${zone} in ${placeName(place)} to a folder`);
  wrap.appendChild(anchor);
  return wrap;
}

function renderData() {
  const zonesHost = $('data-zones');
  closePop();
  zonesHost.replaceChildren();
  recordRows.clear();
  renderCreate();
  if (!encounterData) return;

  $('data-path').textContent = encounterData.path ? `Saved in ${encounterData.path}` : '';
  const filter = $('data-filter').value.trim().toLowerCase();
  const records = (encounterData.encounters || []).filter((record) => !filter
    || [record.zone, record.name, ...record.adds.map((a) => a.name)].join('\n').toLowerCase().includes(filter));
  const list = folders();
  // Only the whole list can be reordered: filtered, a move could swap with a hidden neighbour.
  const ordered = host && !filter;
  // Moving and copying need somewhere to go.
  const placeable = host && list.length > 0;

  let shown = 0;
  list.forEach((folder, index) => {
    const inFolder = records.filter((r) => r.places.includes(folder));
    if (filter && !inFolder.length) return;
    shown += inFolder.length;
    zonesHost.appendChild(folderBlock(folder, index, list.length, inFolder, ordered, placeable));
  });
  const unorganized = records.filter((r) => r.places.includes(UNORGANIZED));
  shown += unorganized.length;
  if (!list.length) {
    // No folders yet: the zones, as they always were.
    zonesHost.append(...zoneBlocks(UNORGANIZED, unorganized, ordered, placeable));
  } else if (unorganized.length) {
    const { block, body } = section('data-folder unorganized', `f|${UNORGANIZED}`,
      [make('span', 'folder-name', 'Unorganized'), make('span', 'muted', ` · ${plural(unorganized.length, 'encounter')}`)]);
    block.dataset.place = UNORGANIZED;
    body.append(...zoneBlocks(UNORGANIZED, unorganized, ordered, placeable));
    zonesHost.appendChild(block);
  }

  $('data-empty').hidden = shown > 0 || (!filter && list.length > 0);
  $('data-empty').textContent = (encounterData.encounters || []).length
    ? 'No encounter matches the filter.'
    : 'No encounters recorded yet. Use "Add +" on a fight in the Encounters tab.';
}

// The "Create folder +" button at the top, or the field to name the new folder.
function renderCreate() {
  const holder = $('data-create');
  holder.replaceChildren();
  if (!host) return;
  if (!creating) {
    holder.appendChild(button('Create folder +', 'create-folder', () => {
      creating = true;
      renderCreate();
    }, 'Make a folder, like an expansion, to organize encounters in'));
    return;
  }
  const form = make('form', 'name-form');
  const input = make('input');
  Object.assign(input, { type: 'text', placeholder: 'Folder name', spellcheck: false, autocomplete: 'off' });
  input.setAttribute('aria-label', 'New folder name');
  const cancel = () => {
    creating = false;
    renderCreate();
  };
  form.addEventListener('submit', (event) => {
    event.preventDefault();
    if (!input.value.trim()) return;
    creating = false;
    send({ type: 'create-folder', folder: input.value });
  });
  input.addEventListener('keydown', (event) => { if (event.key === 'Escape') cancel(); });
  const create = make('button', 'primary', 'Create');
  create.type = 'submit';
  form.append(input, create, button('Cancel', null, cancel));
  holder.appendChild(form);
  input.focus();
}

// A folder: its head (name, count; inside ACT Rename, arrows and remove cross) and its zones.
function folderBlock(folder, index, count, records, ordered, placeable) {
  const name = make('span', 'folder-name', folder);
  const actions = [];
  if (host) {
    const rename = button('Rename', null, () => {
      renaming = folder;
      renderData();
    }, 'Rename this folder');
    const order = orderButtons(index, count, (offset) => send({ type: 'move-folder', folder, offset }), 'this folder', {
      units: () => [...$('data-zones').querySelectorAll(':scope > .data-folder:not(.unorganized)')].map((b) => [b]),
    });
    const removeWrap = make('span', 'remove-wrap');
    const remove = button('×', 'remove-x', () => ask(removeWrap, remove,
      `Delete the folder ${folder}? Encounters only in it go to Unorganized.`,
      [['Delete', () => send({ type: 'remove-folder', folder }), true]], 'left'), `Delete the folder ${folder}`);
    remove.setAttribute('aria-label', remove.title);
    removeWrap.appendChild(remove);
    if (ordered) actions.push(rename, order, removeWrap);
    else actions.push(rename, removeWrap);
  }
  const { block, head, body } = section('data-folder', `f|${folder}`,
    [name, make('span', 'muted', ` · ${plural(records.length, 'encounter')}`)], actions);
  block.dataset.place = folder;
  if (renaming === folder) head.replaceChildren(renameForm(folder));
  if (!records.length) {
    body.appendChild(make('p', 'muted hint', placeable
      ? 'Nothing here yet. Use "Move / Copy" on an encounter or a zone to put it here.'
      : 'Nothing here yet.'));
  }
  body.append(...zoneBlocks(folder, records, ordered, placeable));
  return block;
}

function renameForm(folder) {
  const form = make('form', 'name-form');
  const input = make('input');
  Object.assign(input, { type: 'text', value: folder, spellcheck: false, autocomplete: 'off' });
  input.setAttribute('aria-label', `New name for ${folder}`);
  const cancel = () => {
    renaming = null;
    renderData();
  };
  form.addEventListener('submit', (event) => {
    event.preventDefault();
    const name = input.value.trim();
    renaming = null;
    if (!name || name === folder) return renderData();
    send({ type: 'rename-folder', folder, newName: name });
  });
  input.addEventListener('keydown', (event) => { if (event.key === 'Escape') cancel(); });
  const save = make('button', 'primary', 'Save');
  save.type = 'submit';
  form.append(input, save, button('Cancel', null, cancel));
  setTimeout(() => {
    input.focus();
    input.select();
  });
  return form;
}

// Records grouped by zone, in their order: [{ zone, list }]. Zones match ignoring case, as in EncounterStore.
function byZone(records) {
  const zones = new Map(); // lower-case zone -> { zone, list }
  for (const record of records) {
    const key = record.zone.toLowerCase();
    if (!zones.has(key)) zones.set(key, { zone: record.zone, list: [] });
    zones.get(key).list.push(record);
  }
  return [...zones.values()];
}

// The folders (and Unorganized) other than place, as places to drop on: dropped there, run(place) moves it.
function folderDrops(place, run) {
  return [...$('data-zones').querySelectorAll('.data-folder')]
    .filter((b) => b.dataset.place !== place)
    .map((b) => ({ el: b, drop: () => run(b.dataset.place) }));
}

// The zones of the records shown in place, in the data's order: zones alphabetically, each zone's encounters in
// the user's order.
function zoneBlocks(place, records, ordered, placeable) {
  // Inside ACT, each row ends in its Move / Copy, order arrows and remove cross, as event text rows do.
  const headers = [['Encounter'], ...dataFlags.map((f) => [f.header, 'center']), ['Last updated'],
    ...(host ? [[''], [''], ['']] : [])];
  return byZone(records).map(({ zone, list }) => {
    // Zones stay alphabetical: dragging one (all its encounters here) only moves it to another folder.
    const actions = [];
    if (placeable) {
      actions.push(dragHandle(0, () => {}, `${zone}'s encounters to another folder`, {
        units: () => [[block]],
        drops: () => folderDrops(place, (to) => send({ type: 'place-encounter', zone, from: place, to, copy: false })),
      }));
      actions.push(placeButton(place, zone, null));
    }
    const { block, body } = section('data-zone', `z|${place}|${zone.toLowerCase()}`,
      [make('span', 'zone-name', zone), make('span', 'muted', ` · ${plural(list.length, 'encounter')}`
        + (isUntold(zone) && bandOf(zone) === 'base' ? ' · base, inherited by every stage band' : ''))], actions);
    const table = make('table', 'data-table');
    const head = table.createTHead().insertRow();
    for (const [text, cls] of headers) head.appendChild(make('th', cls, text));
    const tbody = table.createTBody();
    const units = []; // each encounter's row and its detail row, for dragging
    list.forEach((record, index) => units.push(recordRow(tbody, record, place, index, list.length, headers.length, ordered, placeable, units)));
    body.appendChild(table);
    return block;
  });
}

// One encounter's row in place, and the row under it with its details (shown when expanded).
// Returns its rows. units is its zone's rows in this place, for dragging it among them (or onto a folder).
function recordRow(body, record, place, index, count, columns, ordered, placeable, units) {
  const key = `${place}|${recordKey(record)}`;
  const row = body.insertRow();
  if (!recordRows.has(recordKey(record))) recordRows.set(recordKey(record), row);
  row.className = 'record';
  row.tabIndex = 0;
  row.insertCell().append(make('span', 'caret'), document.createTextNode(record.name));
  for (const flag of dataFlags) {
    const cell = row.insertCell();
    cell.className = 'center';
    // The encounter's own yes/no is any boss's; with one boss it's that boss's, so it can be changed here.
    const only = record.bosses.length === 1 ? record.bosses[0] : null;
    const own = record.bosses.some((b) => b[flag.field]);
    const from = !own && inheritedFlag(record, record.bosses, flag);
    cell.appendChild(from
      ? inheritedFlagBox(flag.describe(record.name), from)
      : flagBox(own, flag.describe(record.name),
        host && only ? (value) => setFlag(record, only, flag, value) : null,
        only ? '' : 'Yes when any boss is; change it per boss when the encounter is expanded.'));
  }
  row.insertCell().textContent = record.updated || '';
  if (host) {
    const actions = row.insertCell();
    actions.className = 'et-actions';
    if (placeable) actions.appendChild(placeButton(place, record.zone, record));
    const order = row.insertCell();
    order.className = 'order-cell';
    if (ordered) {
      order.appendChild(orderButtons(index, count,
        (offset) => send({ type: 'move-encounter', zone: record.zone, name: record.name, offset, place }), 'this encounter', {
          units: () => units,
          // Dropped on another folder (or Unorganized), it moves there.
          drops: () => folderDrops(place, (to) => send({ type: 'place-encounter', zone: record.zone, name: record.name, from: place, to, copy: false })),
        }));
    }
    const removeAt = removeCell(row, `Remove ${record.name}`, () => {
      const cross = removeAt.querySelector('button');
      const remove = (where) => send({ type: 'remove-encounter', zone: record.zone, name: record.name, place: where });
      // Elsewhere too: this place or everywhere. Only here: from the encounters data, with everything recorded.
      if (record.places.length > 1) {
        const others = record.places.filter((p) => p !== place).map(placeName).join(', ');
        ask(removeAt, cross, `Remove ${record.name} from ${placeName(place)} only (it stays in ${others}), or everywhere?`, [
          [`Remove from ${placeName(place)}`, () => remove(place), true],
          ['Remove everywhere', () => remove(null)],
        ], 'left');
      } else {
        ask(removeAt, cross, `Remove ${record.name} from the encounters data, with its event texts, triggers, buffs and detrimentals?`,
          [['Remove', () => remove(null), true]], 'left');
      }
    });
  }

  const detail = body.insertRow();
  detail.className = 'record-detail';
  const cell = detail.insertCell();
  cell.colSpan = columns;
  if (record.places.length > 1) {
    cell.appendChild(make('p', 'muted hint', `Also in ${record.places.filter((p) => p !== place).map(placeName).join(', ')}. It's the same encounter there: changes show in every place.`));
  }
  if (record.inherited) {
    cell.appendChild(make('p', 'muted hint', `Inherits from ${record.inherited.from.map(bandOf).join(', ')}: what the same bosses have there shows here too, marked with its band. This band's own entries replace those with the same text or name; "Edit here" makes one.`));
  }
  cell.appendChild(npcList('Bosses', record, record.bosses));
  cell.appendChild(npcList('Adds', record, record.adds, host
    ? (npc) => send({ type: 'remove-add', zone: record.zone, name: record.name, add: npc.name })
    : null));
  for (const feature of features) if (feature.recordSection) cell.appendChild(feature.recordSection(record));

  const setOpen = (open) => {
    detail.hidden = !open;
    row.classList.toggle('open', open);
    row.setAttribute('aria-expanded', String(open));
    if (open) openRecords.add(key);
    else openRecords.delete(key);
  };
  setOpen(openRecords.has(key));
  row.addEventListener('click', () => setOpen(detail.hidden));
  const rows = [row, detail];
  row.addEventListener('keydown', (event) => {
    if (event.target !== row) return; // the buttons' own keys
    if (event.key === 'Enter' || event.key === ' ') {
      event.preventDefault();
      setOpen(detail.hidden);
    }
  });
  return rows;
}

// remove(npc), when given, puts a remove cross at the end of each row. Inside ACT, the flags can be changed.
function npcList(title, record, npcs, remove = null) {
  const box = make('div', 'npc-list');
  box.appendChild(make('h4', null, `${title} (${npcs.length})`));
  if (!npcs.length) {
    box.appendChild(make('p', 'muted', 'None recorded.'));
    return box;
  }
  const table = make('table');
  const head = table.createTHead().insertRow();
  head.appendChild(make('th', null, 'Name'));
  for (const flag of dataFlags) head.appendChild(make('th', 'center', flag.header));
  if (remove) head.appendChild(make('th'));
  const body = table.createTBody();
  for (const npc of npcs) {
    const row = body.insertRow();
    row.insertCell().textContent = npc.name;
    for (const flag of dataFlags) {
      const cell = row.insertCell();
      cell.className = 'center';
      const from = !npc[flag.field] && inheritedFlag(record, [npc], flag);
      cell.appendChild(from
        ? inheritedFlagBox(flag.describe(npc.name), from)
        : flagBox(npc[flag.field], flag.describe(npc.name), host ? (value) => setFlag(record, npc, flag, value) : null));
    }
    if (remove) removeCell(row, `Remove ${npc.name} from the adds`, () => remove(npc));
  }
  box.appendChild(table);
  return box;
}

// What each record inherits from the same bosses in earlier Untold stage bands (EncounterInheritance in Core), as
// record.inherited: { from, eventTexts, effects, npcs }, each entry with the zone it comes from as entry.from.
// Features show these read-only under the record's own; an edit gives the record its own copy, which replaces it.
function attachInherited(data) {
  const byRecord = new Map((data.inherited || []).map((i) => [`${i.zone}\n${i.name}`, i]));
  const entries = (list) => (list || []).map((i) => ({ ...i.entry, from: i.from }));
  for (const record of data.encounters || []) {
    const i = byRecord.get(`${record.zone}\n${record.name}`);
    record.inherited = i ? { from: i.from, eventTexts: entries(i.eventTexts), effects: entries(i.effects), npcs: entries(i.npcs) } : null;
  }
}

// The band an NPC of the record has the flag in, when only an earlier band has it.
function inheritedFlag(record, npcs, flag) {
  const names = new Set(npcs.map((n) => n.name.toLowerCase()));
  return record.inherited?.npcs.find((n) => n[flag.field] && names.has(n.name.toLowerCase()))?.from || null;
}

function onEncounterData(data) {
  attachInherited(data);
  encounterData = data;
  const added = data.updatedId == null ? null : encounters.get(data.updatedId);
  if (added) added.adding = false;
  renderData();
  renderFeatureTabs();
  renderSections();
  for (const encounter of encounters.values()) fillAction(encounter);

  // The blacklist changed: the plugin analyzes everything again; ask for the open one first.
  if (data.reanalyzing && expanded) {
    expanded.encounter.state = 'pending';
    send({ type: 'analyze', id: expanded.encounter.id });
  }

  if (data.updatedId == null) {
    if (data.error) notice(data.error, true);
    else if (data.notice) notice(data.notice, false, data.revertable ? ['revert', () => send({ type: 'revert-import' })] : null);
    return;
  }

  if (data.error) {
    notice(data.error, true);
    toast(data.error, true);
    return;
  }
  const r = data.result;
  const adds = plural(r.adds, 'add');
  const text = r.isNew
    ? `Encounter added${r.folder ? ` to ${r.folder}` : ''}: ${r.name} in ${r.zone} (${adds}).`
    : `Fight added to ${r.name} in ${r.zone} (${adds}${r.addsAdded ? `, ${r.addsAdded} new` : ''})${r.folder ? `; it's in ${r.folder} too` : ''}.`;
  toast(text);
  // The chosen bosses may not be ones the fight's row is matched by, which then still offers "Add +".
  notice(added && !recordOf(added) ? `${text} This fight's row can't tell it's recorded, so it still offers "Add +".` : text);
}

// A short message over the page, wherever it is scrolled to; the notice at the top keeps it after.
let toastTimer = 0;
function toast(text, isError) {
  const box = $('toast');
  box.textContent = text;
  box.classList.toggle('error', !!isError);
  box.hidden = false;
  box.classList.remove('gone');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => box.classList.add('gone'), 3500);
}

$('data-filter').addEventListener('input', renderData);

// ---- export and import (.aug files; EncounterExport in Core) ----

// A tree of checkboxes to pick encounters with: folders (and Unorganized), their zones, then the encounters. An
// encounter in two folders is two lines, picked separately. Each group's box checks everything under it, and
// shows mixed when some are checked; allBox does all of it. onChange runs after any change.
// Returns picks() -> [{ place, zone, name }] of the checked encounters.
function pickTree(tree, allBox, records, folderList, checked, onChange) {
  const boxes = []; // { box, leaves (a group) or pick (an encounter) }
  const refresh = () => {
    for (const node of boxes) {
      if (!node.leaves) continue;
      const on = node.leaves.filter((l) => l.box.checked).length;
      node.box.checked = on > 0 && on === node.leaves.length;
      node.box.indeterminate = on > 0 && on < node.leaves.length;
    }
    onChange();
  };
  const line = (className, label, pick = null) => {
    const li = make('li', className);
    const row = make('label');
    const box = document.createElement('input');
    box.type = 'checkbox';
    box.checked = checked;
    row.append(box, make('span', null, label));
    li.appendChild(row);
    const node = { box, li, pick, leaves: pick ? null : [] };
    boxes.push(node);
    box.addEventListener('change', () => {
      if (node.leaves) for (const leaf of node.leaves) leaf.box.checked = box.checked;
      refresh();
    });
    return node;
  };

  tree.replaceChildren();
  const all = { box: allBox, leaves: [] };
  for (const place of [...folderList, UNORGANIZED]) {
    const inPlace = records.filter((r) => r.places.includes(place));
    if (!inPlace.length) continue;
    const folder = line('export-folder', `${placeName(place)} · ${plural(inPlace.length, 'encounter')}`);
    const zones = make('ul');
    for (const { zone: zoneName, list } of byZone(inPlace)) {
      const zone = line('export-zone', zoneName);
      const items = make('ul');
      for (const record of list) {
        const leaf = line('export-encounter', record.name, { place, zone: record.zone, name: record.name });
        zone.leaves.push(leaf);
        folder.leaves.push(leaf);
        all.leaves.push(leaf);
        items.appendChild(leaf.li);
      }
      zone.li.appendChild(items);
      zones.appendChild(zone.li);
    }
    folder.li.appendChild(zones);
    tree.appendChild(folder.li);
  }
  boxes.push(all);
  allBox.checked = checked;
  allBox.onchange = () => {
    for (const leaf of all.leaves) leaf.box.checked = allBox.checked;
    refresh();
  };
  refresh();
  return { picks: () => boxes.filter((n) => n.pick && n.box.checked).map((n) => n.pick) };
}

// Different encounters among picks (one in two folders is one encounter).
const encounterCount = (picks) => new Set(picks.map((p) => `${p.zone.toLowerCase()}|${p.name.toLowerCase()}`)).size;

// -- export --

const exportDialog = $('export-dialog');
let exportTree = null;

function openExport() {
  exportTree = pickTree($('export-tree'), $('export-all'), encounterData?.encounters || [], folders(), true, refreshExport);
  if (!$('export-name').value.trim()) $('export-name').value = 'AugurACT encounters';
  refreshExport();
  exportDialog.showModal();
  $('export-name').focus();
  $('export-name').select();
}

function refreshExport() {
  if (!exportTree) return;
  const picks = exportTree.picks();
  $('export-count').textContent = picks.length ? `${plural(encounterCount(picks), 'encounter')} will be exported.` : 'Nothing chosen.';
  $('export-save').disabled = !picks.length || !$('export-name').value.trim();
}

$('export-name').addEventListener('input', refreshExport);
// Handled on submit, not on "close" (see the update dialog).
exportDialog.querySelector('form').addEventListener('submit', (event) => {
  if (event.submitter?.value !== 'export') return;
  const picks = exportTree.picks();
  if (!picks.length || !$('export-name').value.trim()) {
    event.preventDefault();
    return;
  }
  // The plugin asks where to save it.
  send({ type: 'export-data', name: $('export-name').value.trim(), picks });
});

$('data-export').addEventListener('click', () => {
  if (!(encounterData?.encounters || []).length) {
    notice('There are no encounters to export yet.', true);
    return;
  }
  openExport();
});

// -- import (replaces everything) --

$('data-import').addEventListener('click', (event) => {
  event.stopPropagation();
  const anchor = $('data-import');
  ask(anchor.parentElement, anchor,
    'Replace the encounters data with an export (.aug):',
    [['Choose file…', () => send({ type: 'import-data' }), true]]);
});

// -- import from (adds the chosen encounters) --

const pickDialog = $('pick-dialog');
let pickState = null; // { token, records, tree, confirming }

$('data-import-from').addEventListener('click', (event) => {
  event.stopPropagation();
  const anchor = $('data-import-from');
  ask(anchor.parentElement, anchor,
    'Add individual encounters from an export (.aug):',
    [['Choose file…', () => send({ type: 'import-from' }), true]]);
});

// The plugin opened the file: choose from its encounters, all unchecked to start.
function onImportPick(data) {
  const records = data.encounters || [];
  $('pick-title').textContent = `Add encounters from ${data.name || 'an export'}`;
  $('pick-source').textContent = [data.file, data.exported && `exported ${data.exported}`].filter(Boolean).join(' · ');
  pickState = { token: data.token, records, tree: null, confirming: false };
  pickState.tree = pickTree($('pick-tree'), $('pick-all'), records, data.folders || [], false, refreshPick);
  showPickStep(false);
  pickDialog.showModal();
}

// The picked encounters you already have (same zone and bosses), which adding replaces.
function pickReplaced() {
  const seen = new Set();
  const replaced = [];
  for (const pick of pickState.tree.picks()) {
    const record = pickState.records.find((r) => r.zone === pick.zone && r.name === pick.name);
    const key = `${pick.zone.toLowerCase()}|${pick.name.toLowerCase()}`;
    if (!record || seen.has(key)) continue;
    seen.add(key);
    if (findRecord(record.zone, record.bosses.map((b) => b.name))) replaced.push(record);
  }
  return replaced;
}

function refreshPick() {
  if (!pickState?.tree) return;
  const picks = pickState.tree.picks();
  const replaced = pickReplaced();
  $('pick-count').textContent = picks.length
    ? `${plural(encounterCount(picks), 'encounter')} will be added${replaced.length ? `, ${replaced.length} of them replacing ones you have` : ''}.`
    : 'Nothing chosen.';
  $('pick-add').disabled = !picks.length;
}

// Choosing, or (confirming) the list of encounters adding will replace.
function showPickStep(confirming) {
  pickState.confirming = confirming;
  $('pick-choose').hidden = confirming;
  $('pick-confirm').hidden = !confirming;
  $('pick-back').hidden = !confirming;
  $('pick-add').textContent = confirming ? 'Replace and add' : 'Add';
  if (confirming) {
    // By zone, each zone's encounters under it.
    $('pick-replaced').replaceChildren(...byZone(pickReplaced()).map(({ zone, list }) => {
      const li = make('li', 'pick-zone', zone);
      const names = make('ul');
      names.append(...list.map((record) => make('li', null, record.name)));
      li.appendChild(names);
      return li;
    }));
    $('pick-add').focus();
  } else {
    refreshPick();
  }
}

$('pick-back').addEventListener('click', () => showPickStep(false));
pickDialog.querySelector('form').addEventListener('submit', (event) => {
  if (event.submitter?.value !== 'add' || !pickState) {
    pickState = null;
    return;
  }
  const picks = pickState.tree.picks();
  if (!picks.length) {
    event.preventDefault();
    return;
  }
  // Encounters it would replace are shown first, to confirm.
  if (!pickState.confirming && pickReplaced().length) {
    event.preventDefault();
    showPickStep(true);
    return;
  }
  send({ type: 'merge-import', token: pickState.token, picks });
  pickState = null;
});

// ---- tabs ----

// Encounters and Encounters data are the page's own; features add theirs after them.
const featureTabs = features.flatMap((f) => f.tabs || []);
const TABS = ['encounters', 'data', ...featureTabs.map((t) => t.key)];

function buildFeatureTabs() {
  const nav = document.querySelector('.tabs');
  let after = $('data-view');
  for (const tab of featureTabs) {
    const button = make('button', null, tab.label);
    Object.assign(button, { type: 'button', id: `tab-${tab.key}` });
    button.setAttribute('role', 'tab');
    button.setAttribute('aria-selected', 'false');
    button.setAttribute('aria-controls', `${tab.key}-view`);
    nav.appendChild(button);
    const view = make('section');
    Object.assign(view, { id: `${tab.key}-view`, hidden: true });
    view.setAttribute('role', 'tabpanel');
    view.setAttribute('aria-labelledby', button.id);
    after.after(view);
    after = view;
  }
}

function renderFeatureTabs() {
  for (const tab of featureTabs) tab.render($(`${tab.key}-view`));
}

function showTab(name) {
  for (const tab of TABS) {
    $(`tab-${tab}`).setAttribute('aria-selected', String(tab === name));
    $(`${tab}-view`).hidden = tab !== name;
  }
}

buildFeatureTabs();
for (const tab of TABS) $(`tab-${tab}`).addEventListener('click', () => showTab(tab));

// ---- data sources ----

function applySummary(encounter, summary) {
  encounter.state = 'done';
  encounter.summary = summary;
  fillRow(encounter);
  if (expanded?.encounter === encounter) renderDetail();
}

function onAnalysis(data) {
  const encounter = encounters.get(data.id);
  if (!encounter) return;
  if (data.error) {
    encounter.state = 'error';
    encounter.error = data.error;
    fillRow(encounter);
    if (expanded?.encounter === encounter) renderDetail();
    return;
  }
  applySummary(encounter, data.summary);
}

function onEncounters(data) {
  if (data.replace) {
    collapse();
    encounters.clear();
    rows.replaceChildren();
    notice('');
  }
  // Replacement lists arrive newest first; single additions are newer than everything shown.
  for (const info of data.items) upsert(info, !data.replace);
  const none = encounters.size === 0;
  $('encounters').hidden = none;
  $('empty').hidden = !none;
  $('empty').textContent = 'No encounters in ACT yet. They appear here as fights end.';
}

buildHeader();

if (host) {
  for (const node of document.querySelectorAll('.host-only')) node.hidden = false;
  $('refresh').addEventListener('click', () => send({ type: 'list' }));

  host.addEventListener('message', (event) => {
    const data = event.data;
    if (data.type === 'config') window.AugurPage.config = data;
    else if (data.type === 'encounters') onEncounters(data);
    else if (data.type === 'analysis') onAnalysis(data);
    else if (data.type === 'encounter-npcs') onEncounterNpcs(data);
    else if (data.type === 'encounter-data') onEncounterData(data);
    else if (data.type === 'notice') notice(data.text, data.error);
    else if (data.type === 'import-pick') onImportPick(data);
    else for (const feature of features) feature.messages?.[data.type]?.(data);
  });
  send({ type: 'ready' });
}

// Standalone page written by the CLI's timeline command.
const inline = document.getElementById('augur-data');
if (inline) {
  const report = JSON.parse(inline.textContent);
  window.AugurPage.config = report.config;
  $('page-title').textContent = report.title || 'AugurACT';
  document.title = report.title || 'AugurACT';
  const list = report.fights.map((f, i) => {
    const encounter = upsert({ id: String(i), title: f.title, zone: f.zone, stage: f.stage, start: f.start, end: f.end, source: f.source }, false);
    applySummary(encounter, f.summary);
    return encounter;
  });
  if (!list.length) $('empty').textContent = 'No fights with mechanics found in these logs.';

  // "#fight=12" opens that fight (0-based, in table order); "&select=barrage:3" also opens that mechanic's
  // item; "&hide=barrage,death" switches those marks off.
  const hash = (name) => (location.hash.match(new RegExp(`${name}=([\\w:,-]+)`)) || [])[1];
  const chosen = list[Math.min(Number(hash('fight') || 0), list.length - 1)];
  if (chosen) {
    for (const key of (hash('hide') || '').split(',').filter(Boolean)) markerShown.set(key, false);
    toggle(chosen);
    chosen.row.scrollIntoView({ block: 'start' });
    const [key, index] = (hash('select') || '').split(':');
    const mechanic = mechanics.find((m) => m.key === key);
    const item = mechanic?.items?.(chosen.summary)[Number(index)];
    if (item && expanded?.timeline) {
      expanded.timeline.select(item);
      showItem(expanded.detail, mechanic, item, fightOf(chosen));
    }
  }
} else if (!host) {
  $('empty').textContent = 'Open this page from the ACT plugin tab.';
}
