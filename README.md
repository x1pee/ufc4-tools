# UFC 4 Tools

Windows utilities for keyboard play, bilingual captions and offline visual modding in UFC 4. The keyboard guide is in Russian. Icons and impact rules target the CUSA14209 v28 layout. The game, launcher, commentary recordings and translations are not included.

## Build

On 64-bit Windows, install Python 3.14 and .NET Framework 4.8. The build uses the framework's C# compiler and the Python standard library.

```powershell
python -B build.py
```

The output goes to `build/KeyboardHUD`. For another build, use `--out` with a fresh directory. If you already have a customized HUD, keep it and its backups separate. The default helper layout places the new `KeyboardHUD` directory alongside `games` and `CUSA14209-merged` in your own installation.

## Keyboard and controls

Run `UFC4KeyboardHUD.exe` to view the guide. Run it with `--watch` for the **F1** guide and the **Insert** subtitle controls. The guide reads `%LOCALAPPDATA%\UFC4Native\bbport.ini`. Use `--config` with an **absolute** path to work on a separate INI. Saving edits creates a backup. Restart the game to load changes.

The `numpad` and `numpad_x` presets are available in the HUD. For the NumPad preset, try these inputs.

| Action | Keys |
| --- | --- |
| High guard | Space |
| Low guard | Hold Num 6 and Space |
| Body hook | Hold C and tap Num 4 or Num 5 |
| Head kick | Hold Num 3 and tap Num 1 or Num 2 |

The guide formats moves using the current bindings. Available moves depend on the fighter and stance. The repository includes 145 action entries, coaching notes and the keycap renderer. The original catalogue retains links to public control references.

## In-game prompts

Use an unmodified compatible UI archive on the first run. **Back up your original UI archive first.** Close the game and run these commands from the installed helper folder. The icons use the default INI.

```powershell
python -B apply_glyphs.py --dry-run
python -B apply_glyphs.py --auto
python -B apply_glyphs.py --restore
```

These are separate operations. The first builds a preview and local backups without writing to the archive. The second selects native prompts if SDL sees a controller, or keyboard prompts otherwise. The last restores the originals. Run without options to request keyboard icons explicitly. Detection happens at invocation. Keep `glyph-backups` for recovery. Very long labels may be refused if a menu tile is too small. The texture and menu passes commit separately. If a pass fails, keep the backup directory and run the restore command before trying again.

## Bilingual overlay

`UFC4CaptionOverlay.exe --watch` displays English above Russian while the target game has focus. It needs a local `caption-index.json` and an event producer. The HUD's Insert panel writes position and separate text and background opacity settings for fights and intermissions.

Create a local index beside the overlay using your own text. This example is synthetic.

```json
{"schema_version":1,"entries":{"intro":{"en":"Welcome back.","ru":"С возвращением.","duration_ms":2500}}}
```

Append one UTF-8 JSON object per line to `caption-events.jsonl`. Send a context event when the scene changes. Use `in_fight` for a round and `outside_fight` for intros and breaks. Generate a fresh UTC timestamp and a unique ID for each line of dialogue. A stale event expires.

```json
{"type":"presentation_context","schema_version":1,"profile":"outside_fight"}
{"type":"caption","speech_id":"intro","event_id":"example-1","timestamp_utc":"2026-01-01T00:00:00Z"}
```

The example timestamp illustrates the format only. The default mode hides dialogue during a fight. `captions/bridge_core.py` contains the parser and resolver for compatible speech traces. A standard game installation does not supply the custom trace feed. No audio, game dialogue, private event logs or native hook binaries are bundled.

## Impact rules

From the repository root, check an original local gameplay archive. The default command reads the member, rebuilds the visual rules in memory and audits the result.

```powershell
python -B impact/patch.py "<path-to-original-patch_inxp900.big>"
```

Add `--out "<new-file.big>"` to write a separate full archive copy on NTFS. Allow space for the whole archive. The output path must be new. Keep your original and all unrelated mods backed up. This tool checks a specific stock gameplay member and refuses unknown versions. The output contains your local game data. **Do not redistribute it.**

The seven regional rules separate cut probability, accumulation, local sprays and mat staining. They read strike intensity and local swelling, preserve the native health logic and reset visible blood between rounds. The included numerical audit checks 8,722 inputs using a simulated rating multiplier. The renderer still controls the exact appearance and placement of stains. `impact/textures.py` exposes separate BC1 mask and BC3 droplet transforms for caller-supplied data.

## Roster inventory

Run `python -B roster/inventory.py "<databigs-folder>" --find mcgregor` to print roster counts and matching record names from the local database. The tool reads archive indexes and checks that their metadata stays unchanged. Registered groups do not establish which fighters an account can select.

## Window placement and integrations

Run `UFC4CaptureWindow.exe --watch --gap 1` before starting the game to fit the window to its monitor with a one-pixel gap for capture. The helper validates the executable path and ignores earlier game processes. Use `--gap 0` for full coverage. CPU tuning is opt-in. If the launcher enables the engine's periodic frame report, leave `BB_FRAME_STATS` unset for normal play.

`integration/ConorHotkeyBridge.cs` is the optional NumPad multiply request adapter for a compatible selection handler. It is included for integration work. The public HUD does not activate a private handler or supply roster content.

## Scope

This is an independent community project. EA, UFC and PlayStation names identify compatibility. Use your own lawful files. Keep generated archives, backups, logs, personal configuration and save data outside version control.
