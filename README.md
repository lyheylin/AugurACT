# AugurACT

An [Advanced Combat Tracker](https://advancedcombattracker.com/) plugin for EverQuest II. It analyzes
parsed encounters to find key events and boss behavior patterns, shows them on an interactive timeline,
and produces trigger regexes.

**Status:** early. The plugin tab lists ACT's encounters; click one for its timeline. A fight's emotes, NPC
speech and narration are grouped by text, with variables like `{player}`, and can be saved to the encounter,
blacklisted, or turned into ACT triggers. Each recorded encounter also keeps a list of its buffs and
detrimentals. See [the plan](docs/PLAN.md) for what's done and what's next.

## Requirements

- .NET SDK 10
- ACT 3.8+ with the EQ2 English parsing plugin, for running the plugin (the tests don't need it)
- Windows with .NET Framework 4.8 and the WebView2 Runtime

## Build and test

```sh
cp Directory.Build.local.props.example Directory.Build.local.props   # then set ActDir
dotnet build
dotnet test
```

Builds and tests work from WSL or Windows. Tests cover `AugurACT.Core` only and need no ACT install.

## Install in ACT

ACT needs a Windows path, so copy the build output somewhere Windows can reach. Setting `AugurDeployDir` in
`Directory.Build.local.props` does this on every build. Close ACT first, because a running plugin locks its
dependency DLLs.

1. Copy everything in `src/AugurACT.Plugin/bin/Debug/net48/` into its own folder, such as
   `%APPDATA%\Advanced Combat Tracker\Plugins\AugurACT\`.
2. In ACT, open **Plugins**, browse to `AugurACT.dll`, then choose **Add/Enable Plugin**.

## Use the plugin

- **Encounters:** the tab lists ACT's encounters. Select one to see its timeline.
- **Search:** Ctrl+F goes to the Encounters tab's search box, which matches encounter (mob) and zone names.
  Enter, F3 or Ctrl+F again moves to the next match; add Shift for the previous one. Esc clears it.
- **Untold dungeons:** the log shows which stage the group committed to, so fights are listed under their zone with
  the stage band behind it, like `[Untold Heroic] (Stages 1-5)`, and their stage. Each band is recorded as its own
  zone. **Add +** on an Untold fight chooses its band or the base (the zone without a band, shared by every band);
  the first time a dungeon is added, it also asks how many stages share the same mechanics (5 this expansion, 20 the
  last), kept in ACT's `Config\AugurACT.settings.json`. A band's encounter also shows, read-only, what the same
  bosses have in the base and earlier bands; **Edit here** gives the band its own copy, which replaces the inherited
  one. Encounters recorded before bands existed are in the base.
- **Add +:** records the fight's encounter under its zone and main NPCs, with its adds. Once the encounter is
  recorded, the button becomes **View encounter →**, which opens it on the Encounters data tab.
- **Event texts:** each fight's emotes, NPC speech and narration, grouped by text. Add them to the recorded
  encounter, or blacklist them.
- **Triggers:** give an event text an ACT trigger whose regex matches the line as the game wrote it. Copy it
  as ACT's XML, or import it straight into ACT.
- **Buffs and detrimentals:** record an encounter's effects by hand, with their icon, description, notes and
  tooltip screenshots. Paste a screenshot of a tooltip and the icon, name and description are filled in from it
  (Windows' OCR: check the numbers). Write `{Name}` in any description or note to refer to one; hovering it
  shows the effect as a game-style tooltip.

## Analyze saved logs

The CLI runs the same analysis over saved log files, so rules can be tuned without launching ACT or the game.

```sh
dotnet run --project src/AugurACT.Cli -- timeline "/path/to/logs/" --since 2026-10-01 --html encounter-timeline.html
dotnet run --project src/AugurACT.Cli -- texts "/path/to/logs/" --data AugurACT.encounters.json
dotnet run --project src/AugurACT.Cli -- summary "/path/to/eq2log_Character.txt"
```

- `timeline` cuts the logs into fights the way ACT does and writes the plugin's page as a file that opens
  from disk.
- `texts` lists each fight's event texts with their variables.
- `summary` prints counts per event type, NPCs with speech or emotes, and the most common unrecognized lines.

`timeline` and `texts` take `--data` to leave out what the encounters data file blacklists, and to read each
Untold dungeon's stages per band from `AugurACT.settings.json` beside it (5 otherwise). Both list Untold fights
with their stage band and stage, as the plugin does. Their output holds player names, so keep it out of the
repository.

## Documentation

- [Plan](docs/PLAN.md): goals, phases and open questions
- [Architecture](docs/ARCHITECTURE.md): project layout and design constraints
- [EQ2 log format](docs/EQ2-LOG-FORMAT.md): what real logs contain
- [Mechanics](docs/MECHANICS.md): boss mechanics AugurACT recognizes, and how
- [Adding a mechanic](docs/ADDING-A-MECHANIC.md): the steps and pitfalls

## Logs and privacy

Real EQ2 logs contain other players' names and private chat, so don't commit them. `.gitignore` excludes
`eq2log_*.txt`; test fixtures should be synthetic.
