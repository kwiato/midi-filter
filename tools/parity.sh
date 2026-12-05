#!/usr/bin/env bash
# Parity check: the C# filter (midi-filter.exe --replay) must forward exactly the same stream
# as the JS filter (filter-core.mjs) on both reference logs, with two configs:
#   a = midi-map.json as is
#   b = same + CC3/CC4 blocked + CC88 drift
# Run from Git Bash after filter-app/build.ps1. Rerun after any change to either filter.
set -u
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
EXE="$ROOT/dist/midi-filter/midi-filter.exe"
W="$(mktemp -d)"
node -e '
const fs=require("fs");const m=JSON.parse(fs.readFileSync(process.argv[1]));
fs.writeFileSync(process.argv[2]+"/cfg-a.json",JSON.stringify(m));
fs.writeFileSync(process.argv[2]+"/cfg-b.json",JSON.stringify({...m,blocked:[{kind:"cc",ch:1,num:3},{kind:"cc",ch:1,num:4}],drift:[{kind:"cc",ch:1,num:88}]}));' "$ROOT/midi-map.json" "$W"
fail=0
for L in session-2026-12-05T11-13-44 session-2026-12-05T11-28-45; do for C in a b; do
  node "$ROOT/tools/parity.mjs" "$ROOT/logs/$L.ndjson" "$W/cfg-$C.json" "$W/js.txt" >/dev/null
  "$EXE" --replay "$(cygpath -w "$ROOT/logs/$L.ndjson")" --config "$(cygpath -w "$W/cfg-$C.json")" --replay-out "$(cygpath -w "$W/cs.txt")" >/dev/null
  tr -d '\r' < "$W/cs.txt" > "$W/cs2.txt"
  if cmp -s "$W/js.txt" "$W/cs2.txt"; then echo "$L cfg-$C: IDENTICAL ($(wc -l < "$W/js.txt") msgs)"
  else echo "$L cfg-$C: DIFF"; diff "$W/js.txt" "$W/cs2.txt" | head -5; fail=1; fi
done; done
rm -rf "$W"
exit $fail
