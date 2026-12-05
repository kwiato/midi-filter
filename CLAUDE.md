# midi-filter: notes for Claude

Everything known from the sessions on 2026-12-05 (the first machine). The user writes in Polish; answer in Polish. They asked for ADHD-friendly output: next action first, numbered steps, state restated each turn, no tangents.

## Goal

A custom MIDI controller (Arduino Leonardo) has some faulty controls. A PC-side filter sits between it and Resolume and drops the bad signals:

`controller → midi-filter.exe → loopMIDI port "Kontroler-Filtered" → Resolume`

Resolume > Preferences > MIDI: "Arduino Leonardo" input OFF, "Kontroler-Filtered" input ON.

## Hard rules (the user repeated these)

- **Never change anything in the controller.** Never open its CDC serial port (a 1200-baud open resets a Leonardo into the bootloader), never send MIDI to its OUT port, never flash it. Only read from its MIDI IN.
- The filter writes only to a virtual port. Its code refuses any output whose name looks like the controller (`--out "Arduino Leonardo"` → refused). Keep that guard.
- Do not install system-wide MIDI plumbing without asking. Windows MIDI Services was only a preview (Preview 15, 2026-12-04) and its Transports package replaces system MIDI components. loopMIDI (`winget install TobiasErichsen.loopMIDI`, 1.0.16) is the chosen virtual port.
- The first machine runs SentinelOne. It killed the session and deleted `midi-filter.exe`, `build.ps1` and `start*.bat` while the exe was being tested (scripts were recovered from the session transcript). Unsigned exe + rapid rebuild/run seems to trigger it.

## Controller facts

- USB VID 2341 PID 8036, Windows name "Arduino Leonardo". All CC on channel 1, sent only on change, silent at rest.
- 53 CCs seen; numbering looks like 11*row+col (0–4, 11–15 … 110–112). 46 placed controls all reach 0–127. Some physical controls send nothing.
- Strip 0 (CC0–4) is faulty: CC0/CC2 send only 0 (ignored); CC0–4 chatter "0" together every ~34 ms; CC3 and CC4 send identical values when the faulty control moves. The user considers CC3/CC4 unreliable → mark "Uszkodzona" (blocked).
- One faulty control has no CC of its own: moving it makes the controller re-send ALL CCs with near-current values (bursts of 52–55 CCs).
- CC88 creeps upward on its own (68→105 over ~40 s, 1 step per 0.3–1.5 s) → "Pełza sama" (drift).

## Files

| Path | What |
| --- | --- |
| `index.html`, `server.mjs` | Web mapper. `node server.mjs` → http://localhost:5178/, Web MIDI, read-only. `?demo` = fake signals. POST /log → `logs/session-*.ndjson`, POST /state → `midi-map.json`. |
| `filter-core.mjs` | JS filter, used by the mapper as a preview. Reference implementation. |
| `filter-app/midi-filter.cs` | C# 5 port of filter-core.mjs (the filter itself). |
| `filter-app/Engine.cs` | winmm MIDI in/out + filter thread, shared by GUI and console mode. `Inject()` for demo. |
| `filter-app/Program.cs` | Args, config, `midi-map.json` load/atomic save with backup, `--demo`, `--console`, `--list`, `--replay`. |
| `filter-app/Gui.cs` | WinForms window modelled on the web mapper: ports, stats, Bypass, map with live values, side panel (Uszkodzona / Pełza sama), inbox + ignored lists, edit mode, autosave. |
| `filter-app/build.ps1` | Builds `dist/midi-filter/midi-filter.exe` with Windows' own csc v4 (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`, no SDK needed) + zip. `dist/` is gitignored. |
| `filter-app/start.bat`, `start-konsola.bat`, `INSTRUKCJA.txt` | Package for the show PC (Polish install/run/check/emergency guide). |
| `tools/parity.sh`, `tools/parity.mjs` | Parity check JS vs C# on the two reference logs. |
| `logs/` | Session captures (2026-12-05). Reference logs: `session-2026-12-05T11-13-44` and `session-2026-12-05T11-28-45` (hard test). `midi-map-backup-2026-12-05-1158.json` = the user's 48-control map backup. |
| `midi-map.json` | Current map (`ignored`, `blocked`, `drift`, controls, layout). `midi-map (1).json` is a second browser export from 12:17; it differs, check which one the user wants. |

## Filter rules (both implementations, keep them in step)

| Rule | Drops |
| --- | --- |
| ignored | signals marked "Ignoruj" |
| blocked | controls marked "Uszkodzona" |
| burst | 8+ distinct controls within 15 ms → everything for 300 ms |
| twin | two controls changing to the same value within 3 ms → both for 300 ms |
| drift | only "Pełza sama" controls: slower than 2 steps / 250 ms; a fast move passes with 300 ms settling |
| repeat | same value as last sent |

Decision delay 5 ms. Results: on log 11-13-44 the filter keeps 98.5% of real changes. On the hard test (3 faulty-control episodes, ~1800 msgs) 5 messages got through, all =0 at burst start. The older 6-in-40 ms burst rule gave false positives.

Exe over a Chrome page because Chrome throttles timers in an occluded window (Resolume fullscreen).

## State when the first machine was abandoned

1. Console-only exe: parity with JS **verified** (all 4 log×config runs IDENTICAL, up to 3442 msgs). Controller guard verified. Live read of the controller input worked.
2. GUI version (Engine/Program/Gui split, `--demo`): **compiles**, but the parity rerun and the GUI demo test never finished: SentinelOne removed the exe mid-run. Next: build, run `tools/parity.sh`, run `midi-filter.exe --demo` and check the window.
3. Never tested: sending to loopMIDI and into Resolume (no virtual port on the first machine). Unknown whether Resolume's existing shortcuts are tied to the device name "Arduino Leonardo" (then they must be remapped to "Kontroler-Filtered"; CC numbers stay the same).
4. `INSTRUKCJA.txt` still mentions `lista-portow.bat`, which was dropped when the GUI came in (the port lists are in the window; `midi-filter.exe --list` still works). Update the guide.
5. The user still has to mark CC3/CC4 as Uszkodzona and CC88 as Pełza sama in the map; the committed `midi-map.json` may predate that.

## Testing tips

- Test the web mapper only on a copy with `PORT=5179`: a demo run writes `midi-map.json` and would overwrite the user's map.
- A headless Chrome over CDP (`--headless=new --remote-debugging-port=...`) worked for driving the mapper page.
