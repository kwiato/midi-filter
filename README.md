# MIDI mapper

Local page for mapping and monitoring the custom MIDI controller (Arduino Leonardo). Read-only: it only listens, never sends to the controller.

```
node server.mjs
```

Open http://localhost:5178/ in Chrome or Edge and allow MIDI access. `?demo` gives fake signals without the controller.

- A new signal (CC / note / pitch bend) shows up under "Nowe sygnały". Pick Gałka, Suwak or Przełącznik, or Ignoruj.
- Drag elements with the mouse (grid 10 px). "Edycja układu" switches dragging on and off.
- Click an element: name, type, the last 15 s of signal, range, burst count, "Uszkodzona" flag.
- Bursts: 6+ distinct signals within 40 ms get an orange outline (possible ghosting from a floating input).
- The layout saves itself in the browser. "Eksport JSON" writes `midi-map.json` with a `blocked` list: input for the later filter.

## Filter (filter-core.mjs)

Decides what the DAW would get. Always runs as a preview; sends only when an output port is picked in "wyjście", and the code refuses the controller's own port (only a virtual port makes sense). Messages wait 5 ms for a decision.

| Rule | Drops |
| --- | --- |
| ignored | signals marked "Ignoruj" |
| blocked | controls marked "Uszkodzona" |
| burst | 8+ different controls within 15 ms → everything for 300 ms (the controller re-sending all values) |
| twin | two controls changing to the same value within 3 ms → both for 300 ms (CC3 + CC4 following the faulty control) |
| drift | only for elements marked "Pełza sama": changes slower than 2 steps per 250 ms (a slider creeping on its own); a fast move passes along with 300 ms of settling |
| repeat | same value as the last one sent |

Each decision is logged as `filter` / `filter-burst` / `filter-twin`.

## Logs

Every page session writes `logs/session-<start time>.ndjson`, one JSON per line:

- `midi`: every message (except clock): `raw` hex, `key`, `v`, `prev`, `dt` (ms since this signal's last message), `role` (placed / ignored / inbox), `burst` id, `near` (distinct signals within 40 ms). The timestamp comes from Web MIDI (`pt`, ms) plus wall-clock `t`.
- `burst-start` / `burst-end`: burst id, duration, message count, per-signal counts.
- `action`: new-signal, place, ignore, unignore, type, broken, rename, move, remove, reset-stats, import, export, reset; with the signal's state at the moment of the decision.
- `session`, `devices`, `device`: start, burst rule, MIDI port list, connect/disconnect.

`midi-map.json` is updated automatically after every change in the layout. "Wyczyść" does not overwrite it.

The controller may serve only one app at a time: close the DAW if the page sees no input.
