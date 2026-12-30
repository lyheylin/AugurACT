# Architecture

## Layout

```
src/AugurACT.Core      netstandard2.0   Log parsing and analysis. No ACT or UI references.
src/AugurACT.Plugin    net48            ACT entry point. Builds AugurACT.dll. Must stay minimal (see below).
src/AugurACT.Ui        net48            WebView2 host control, and reading effect screenshots (EffectImageReader, Windows OCR).
src/AugurACT.Ui/web                     The page shown in the plugin tab. The CLI inlines it into a standalone page.
src/AugurACT.Ui/web/mechanics           One .js and one .css per mechanic: its columns, marks, panel, section and legend.
src/AugurACT.Ui/web/page.js             AugurPage: registry for page features (tabs, encounters data sections).
src/AugurACT.Ui/web/eventtexts          One page feature: format.js (templates, timers), dialog.js, trigger.js, feature.js, css.
src/AugurACT.Ui/web/effects             Buffs and detrimentals: each encounter's list and the add / edit dialog.
src/AugurACT.Core/EventTexts            Event texts in Core: detector, template format, timer, trigger regex and XML, store edits, requests.
src/AugurACT.Core/Effects               Buffs and detrimentals in Core: records, store edits, image folder, tooltip icon and text.
src/AugurACT.Cli       net10.0          Runs Core over saved log files to tune rules. Runs on Linux/WSL.
data/boss-mechanics.json                Boss catalog built by the CLI. Holds no player names.
tests/AugurACT.Core.Tests  net10.0      xUnit tests for Core. Runs on Linux/WSL.
```

## Data flow

```
ACT ZoneList / OnCombatEnd -> EncounterBridge -> page: encounter list
ACT OnLogLineRead (every line) -> EncounterBridge -> UntoldStages (Untold dungeon stages)
page: ready, list, analyze, encounter-npcs, update-encounter -> EncounterBridge -> background thread -> Core
                                                                                    |
                         page <- PostWebMessageAsJson (UI thread) <- analysis, encounter-data
```

The page and plugin exchange small JSON messages, defined in `Core/Host/HostMessages.cs`:

| From page | Plugin answers with |
| --- | --- |
| `ready` | `config` (rules defined in Core that the page needs, like event text variables and the Untold stage band format), then as for `list` |
| `list` | `encounters` (the whole list, newest first) and `encounter-data` |
| `analyze` (id) | `analysis` (the encounter's summary with its barrages and player deaths) |
| `encounter-npcs` (id) | `encounter-npcs`: the fight's enemy NPCs, most damage taken first; for an Untold dungeon's fight also `untold` (base zone, stage, the dungeon's band width or null) |
| `update-encounter` (id, bosses, folder; for an Untold fight also base, bandWidth) | `encounter-data` with the update's result. A `bandWidth` for a dungeon the settings don't have is saved first, and the list is sent again |
| `copy-trigger`, `import-trigger` (trigger) | `notice`. Handled on the UI thread (`ActTriggers`): ACT's XML on the clipboard, or `AddEditCustomTrigger` |
| `export-data` (name, picks) | `notice`. The export is built on the worker thread (`EncounterExport`); the save dialog runs on the UI thread |
| `import-data` | The open dialog runs on the UI thread, then `encounter-data` with a notice. The current data is first saved as `AugurACT.before-import.aug` next to it, and the answer is `revertable` |
| `import-from`, then `merge-import` (token, picks) | The open dialog runs on the UI thread; the file's encounters come back as `import-pick` (with a token) for the page to choose from. `merge-import` adds the picks (`EncounterExport.MergeInto`), saving the current data first, and answers `encounter-data`, `revertable` |
| `revert-import` | `encounter-data`: the data saved before the last import, put back without a new backup |
| `add-effect-image` (requestId, data, asIcon) | `effect-image`: the image saved in the images folder, and for a screenshot the icon cut from it and the text read (`EffectImageReader`, on the worker thread) |
| Any edit in `StoreEditSet` (today: `remove-add`, `remove-encounter`, `move-encounter`, `set-npc-flag`, `place-encounter`, `create-folder`, `rename-folder`, `move-folder`, `remove-folder`, `add-event-text`, `remove-event-text`, `blacklist-event-text`, `unblacklist-event-text`, `add-event-trigger`, `edit-event-trigger`, `remove-event-trigger`, `move-event-text`, `save-effect`, `remove-effect`, `move-effect`) | `encounter-data` with a notice, and `reanalyzing` when the edit changed the scan options; every encounter is then analyzed again. `add-event-trigger` and `edit-event-trigger` with `import: true` ("Save & Import") also add the saved trigger to ACT once saved, on the UI thread, and the one notice says both |

A newly ended encounter arrives as `encounters` with `replace: false`. After a list, the plugin analyzes every
encounter in the background, newest first; requests from the page go ahead of that queue. Encounter ids are
built from the zone and encounter start times and ACT's `EncId`, and looked up again in `ZoneList` if needed.

**ACT keeps adding lines after `OnCombatEnd`**, most of all during an import. Enumerating `LogLines` then
throws "Collection was modified", so the plugin copies lines by index, and treats a cached summary as stale
when the encounter's line count has changed since.

## Mechanics

Each mechanic is a detector in Core and a pair of files in the page, joined by one list on the summary:

```
Core   IMechanicDetector (BarrageDetector, DeathDetector, EventTextDetector)  <- MechanicSet.Create, with a ScanContext and PlayerRoster
       EncounterSummary.Build runs them all over an encounter's lines -> summary.barrages, .deaths, .eventTexts, .players
Plugin EncounterBridge sends the summary as "analysis"; CLI "timeline" cuts logs into fights (FightSplitter) and embeds it
Page   web/timeline.js draws lanes and the axis; web/mechanics/*.js register columns, marks, panels and legend
```

Adding one is described in [Adding a mechanic](ADDING-A-MECHANIC.md).

## Untold dungeon stages

ACT doesn't know which stage an Untold dungeon was run at; the log says so once per instance (see
[EQ2 log format](EQ2-LOG-FORMAT.md)). The pieces:

```
Core   Eq2/ZoneEntry                 "You have entered ..." read one way, for fights, barrages and stages
       Encounters/UntoldStages       stage marks per zone, by time; Readers feed it one line stream each;
                                     Label gives "Zone [Untold Heroic] (Stages 1-5)"; UntoldBandConfig is the format for the page
       Host/PluginSettings           Config\AugurACT.settings.json: each dungeon's stages per band
       Mechanics/EncounterInheritance what a band gets from earlier bands and the base, worked out on each send
Plugin EncounterBridge               OnLogLine (ACT's parse thread) and one read of ACT's current log at start feed
                                     UntoldStages; ZoneOf labels every fight it lists
CLI    TimelineCommand.ScanAll       one UntoldStages per character, fed while fights are cut, labels applied after
Page   AugurUtil (util.js)           baseZone, bandOf, withBand, matchRecords, all from config.untoldBands
```

- **The band is part of the zone name.** A fight's zone is ACT's zone with its band behind it, and that string is
  what the list shows, what "Add +" records and what the page matches records by, so banded encounters need no new
  fields. Boss catalog lookups and analysis keep ACT's own zone name. A zone without a band is the dungeon's
  **base**; trigger categories use it too, since ACT's zone restriction compares ACT's name.
- **Inheritance is display-only.** `EncounterDataMessage.inherited` lists, per banded encounter, the event texts
  and effects it doesn't have itself from the same bosses in the base and earlier bands, nearest first, and the
  earlier NPCs for their flags. Nothing is stored. An edit made in a later band saves the band's own copy
  (`EventTextStore` starts it from the inherited entry, triggers included), which then replaces the inherited one.
- **Band width is per dungeon.** It is asked in the "Add encounter" dialog the first time one of the dungeon's
  encounters is added, and kept in the settings file, not in the encounters data or exports.
- **Cost on ACT's parse thread** is three ordinal `IndexOf` checks per line (`UntoldStages.MightMatter`); only the
  rare lines that pass are parsed.

## Extension points

Each kind of addition has one place to register, so a feature lives in its own files:

| To add | Core | Page |
| --- | --- | --- |
| A mechanic found in the log | An `IMechanicDetector` in `MechanicSet`, a list on `EncounterSummary` | `web/mechanics/<name>.js` + `.css`, `AugurTimeline.register` |
| A list under the timeline | | `section` on the mechanic |
| An edit to the encounters data | Data on `EncounterStore`/`EncounterRecord` (and `EncounterDataMessage.With`); a `StoreEdit<T>` per request type, listed in `StoreEditSet` | `AugurPage.ctx.send({ type, ... })` |
| A user setting that changes analysis | A property on `ScanOptions`, filled in `ScanOptions.From`; read from `ScanContext.Options`; its edits return `changesScanOptions` | |
| A tab, or a section per recorded encounter | | `AugurPage.register({ tabs, recordSection })` in its own folder under `web/` |
| A plugin message only one feature reads | A message class in `HostMessages` | `messages: { type: handler }` in `AugurPage.register` |
| Rules the page must apply the same way as Core | A field on `PageConfigMessage`, built from the Core definition (like `UntoldBandConfig`) | Read `AugurPage.config`; never copy the rule into JS |
| A plugin setting that isn't encounters data | A property on `PluginSettings` (`Config\AugurACT.settings.json`) | |

The plugin (`EncounterBridge`) and `app.js` don't change for any of these. Each feature's page files still need a
`<script>`/`<link>` line in `index.html`; the CLI page inlines whatever it lists.

Event texts use all of them: `EventTextDetector` (mechanic), `EventTextRequests` and `EventTextStore`
(store edits), `ScanOptions.EventTextBlacklist` (setting), `mechanics/eventtext.js` (timeline and section) and
`web/eventtexts/` (dialogs, Blacklist tab, encounters data list). Their ACT triggers add `copy-trigger` and
`import-trigger`, the only page requests that need ACT itself, so they live in the plugin (`ActTriggers`).

Buffs and detrimentals are a store edit and a record section too (`EffectRequests`, `web/effects/`), plus images.
These live in `Config\AugurACT.images\`, named by a hash of their bytes, and the page loads them from a second
virtual host, `https://augur-images.act/`. A screenshot is saved as soon as it is added to the dialog, so images
no effect names are pruned a day later, when the plugin first loads the store. Its icon is found by
`TooltipLayout` (the biggest square patch of colour that isn't text or frame), and its text is read with Windows'
own OCR (`Windows.Media.Ocr`, through the `Microsoft.Windows.SDK.Contracts` reference package, which ships no
files) and tidied by `TooltipText`. OCR on these tooltips is a draft: words are mostly right, long numbers often
aren't.

Event texts and effects stay in the order the user gives them: new ones go at the end, and the up / down arrows
(`AugurUtil.orderButtons`) send `move-event-text` and `move-effect`, which `ListOrder.Move` applies.

Descriptions and notes can refer to an effect as `{Name}`: `effects/refs.js` (`AugurEffectRefs.text`) writes any
such text with the names it finds as links, looked up in the text's own encounter first and then in every
recorded one, and hovering a link shows the effect as a game-style tooltip built from its entry. Event text
descriptions use it too, so a feature showing user text should write it through `AugurEffectRefs.text`.

## Design rules

**Core stays free of ACT and WinForms.** All analysis must run and be tested from WSL against real logs,
without ACT or the game. This is what makes anecdotal rule tuning practical. The plugin only adapts ACT's
data and hosts the UI.

**Don't block ACT's parse thread.** Analysis and encounter store writes run on one background thread, and results
return to the UI thread through ACT's main form.

**No real player names in the repository.** Docs, tests, code comments and data use made-up names (`Healerc`,
`Tanka`, `Archerss`, `Selfy`, NPCs like `Bossy`) and never name a character: not other players, and not the
user's own characters. Log examples copied from real fights get their player names replaced. Boss and NPC
names are fine. Before committing, sweep new text against player names taken from the logs (the `players` of
each fight in a CLI timeline page) and check that a made-up name doesn't occur in the logs.

**Send JSON to the page, never HTML.** Log text includes player names and chat, so the page writes it with
`textContent`, and a Content Security Policy limits it to bundled files.

## Plugin loading

| Concern | Handling |
| --- | --- |
| ACT loads plugins from raw bytes, so .NET can't search the plugin's folder | `AssemblyResolve` handler looks there |
| Native `WebView2Loader.dll` isn't found by default | `SetLoaderDllFolderPath` selects the x64 or x86 copy |
| ACT's folder may not be writable | WebView2 data goes in `%LOCALAPPDATA%\AugurACT\WebView2` |
| `file://` restrictions on the page | Files are served from the virtual host `https://augur.act/` |

**Keep `AugurACT.dll` free of WebView2 code.** ACT calls `GetTypes()` on the plugin before `InitPlugin`, so
before the resolve handler exists. Any type there that forces a dependency to load makes the plugin fail with
"Could not load file or assembly". Not every reference does this. Reference-type fields are fine, but value-type
fields are not, and that includes the `TaskAwaiter<CoreWebView2Environment>` the compiler generates for an `await`.
WebView2 code therefore lives in `AugurACT.Ui`, which is first touched only after the handler is registered.

## Build

- `Advanced Combat Tracker.exe` is referenced at build time through `ActDir` but never copied or committed.
  Set `ActDir` in `Directory.Build.local.props`, which is gitignored.
- Setting `AugurDeployDir` in the same file copies the output there after each build.

## Known risks

- **.NET version:** ACT 3.8.5 declares .NET Framework 4.7 in its config, while this plugin targets 4.8. The
  CLR loads it as long as 4.8 is installed, which is standard on current Windows.
- **Test runtime:** tests run on .NET 10 while the plugin runs on .NET Framework. Regex behavior could differ
  at the edges, and Core can't use APIs beyond netstandard2.0 anyway.
